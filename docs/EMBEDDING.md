# Embedding Switchboard

Switchboard ships as a NuGet package (`SwitchboardApplicationProxy`) as well as a server, and an application can
run the whole gateway inside its own process: the HTTP and TCP listeners, routing, health checks, history, and
analytics. This guide is for that application. Most of it is about the hooks added in v7.1.0, which let the
application's own code decide each request, rewrite it, change the response on the way back, see every WebSocket
message, take over TCP sessions, and hear how each request and session ended. The first sections cover what every
embedder meets on the first day: how the daemon starts and stops, what it writes, and how to give it a
configuration built in code.

Every C# example below is taken from the sample gateway in [`src/SampleGateway`](../src/SampleGateway), a
multi-tenant gateway that uses each of these features and runs with one command. The examples are copied from the
sample's source: `scripts/check-embedding-guide.py` fails CI when a code block here differs from the region of the
sample it quotes, and the `V71Int_EmbeddingGuide` test suite runs the sample end to end. Read from top to bottom,
the guide shows every part of the sample that touches Switchboard.

If the logic you need is small, a Python or JavaScript script may do. Add the `SwitchboardApplicationProxy.Scripting`
package (v7.5.0) and scripts run as decision hooks and response transforms, next to your own. See
[SCRIPTING.md](SCRIPTING.md#in-your-own-application).

## Contents

- [The sample gateway](#the-sample-gateway)
- [Lifecycle](#lifecycle)
  - [Starting and stopping](#starting-and-stopping)
  - [Assigning callbacks](#assigning-callbacks)
- [Host options](#host-options)
  - [Default administrator and secrets](#default-administrator-and-secrets)
  - [Shared state from the host](#shared-state-from-the-host)
  - [A DNS provider for ACME DNS-01](#a-dns-provider-for-acme-dns-01)
- [Configuration in code](#configuration-in-code)
  - [Settings and an in-memory store](#settings-and-an-in-memory-store)
  - [Applying a configuration](#applying-a-configuration)
  - [History and analytics switched off](#history-and-analytics-switched-off)
- [Callbacks and handler keys](#callbacks-and-handler-keys)
- [The request pipeline and its hook points](#the-request-pipeline-and-its-hook-points)
- [The decision hook](#the-decision-hook)
  - [What the hook sees](#what-the-hook-sees)
  - [What the hook returns](#what-the-hook-returns)
  - [Requests that match no endpoint](#requests-that-match-no-endpoint)
  - [Telling 401 from 403 in the legacy callback](#telling-401-from-403-in-the-legacy-callback)
  - [Decision failures](#decision-failures)
- [Request bodies](#request-bodies)
- [Request body filters](#request-body-filters)
  - [Asking for a filter](#asking-for-a-filter)
  - [Writing a filter](#writing-a-filter)
  - [Where the filter runs](#where-the-filter-runs)
  - [Rejecting mid-stream: what the client sees](#rejecting-mid-stream-what-the-client-sees)
  - [Filter failures](#filter-failures)
- [Response transforms](#response-transforms)
  - [Asking for a transform](#asking-for-a-transform)
  - [Transforming a response](#transforming-a-response)
  - [Transforming server-sent events](#transforming-server-sent-events)
  - [What is never transformed](#what-is-never-transformed)
  - [Transform failures](#transform-failures)
- [Caching and compression](#caching-and-compression)
- [WebSocket interception](#websocket-interception)
  - [Registering an interceptor](#registering-an-interceptor)
  - [Messages and verdicts](#messages-and-verdicts)
  - [Closing a connection from the application](#closing-a-connection-from-the-application)
  - [WebSocket failures](#websocket-failures)
- [TCP session handlers](#tcp-session-handlers)
  - [The factory and the handler](#the-factory-and-the-handler)
  - [TcpSessionContext](#tcpsessioncontext)
  - [Dialing origins and relaying](#dialing-origins-and-relaying)
  - [What still applies to a handler session](#what-still-applies-to-a-handler-session)
- [Completion callbacks](#completion-callbacks)
  - [Which requests get a summary](#which-requests-get-a-summary)
  - [GatewayRequestSummary](#gatewayrequestsummary)
  - [TcpSessionSummary](#tcpsessionsummary)
  - [The queue, drops, and shutdown](#the-queue-drops-and-shutdown)
- [Origins and drain](#origins-and-drain)
  - [Learned affinity in process](#learned-affinity-in-process)
- [Several instances](#several-instances)
- [Telemetry for hooks](#telemetry-for-hooks)
- [Security checklist](#security-checklist)
- [Performance](#performance)

## The sample gateway

The sample puts three tenants (`acme`, `initech`, and the suspended `globex`) in front of one internal service
that knows projects only by internal names such as `p-7f3a91`. Tenants call with a bearer token and use their own
names for their projects (`images`, `videos`). The gateway authenticates every call, refuses what it must, maps
names on the way in and back on the way out, and counts usage per tenant. It brings its own origins, an HTTP
service with JSON, server-sent events, and a WebSocket echo, plus a TCP echo server, so nothing else has to run.

```bash
cd src/SampleGateway
dotnet run            # gateway on 127.0.0.1:8100 (HTTP) and :8101 (TCP); origins on :8102 and :8103
dotnet run -- 9100    # or another base port: the four ports follow it
```

It prints a `curl`, `websocat`, or `nc` command for each feature. [Its README](../src/SampleGateway/README.md)
walks through them with the output to expect. Here is where each piece lives and which section of this guide
explains it:

| Feature | Sample source | Section |
|---|---|---|
| Building, starting, and stopping the daemon | `SampleGatewayHost.cs` | [Lifecycle](#lifecycle) |
| In-memory store, no management API, configuration in code | `SampleGatewayHost.cs` | [Configuration in code](#configuration-in-code) |
| 401, 403, and 404 from the gateway; path and query rewrites | `TenantGate.cs` | [The decision hook](#the-decision-hook) |
| A JSON request body rewritten before it reaches the origin | `TenantGate.cs` | [Request bodies](#request-bodies) |
| Internal names mapped back in JSON responses and server-sent events | `TenantResponseTransforms.cs` | [Response transforms](#response-transforms) |
| A WebSocket field renamed in both directions | `ProjectSocketInterceptor.cs` | [WebSocket interception](#websocket-interception) |
| A TCP password line, then a plain relay | `PasswordGateHandler.cs` | [TCP session handlers](#tcp-session-handlers) |
| Per-tenant usage counters | `UsageMeter.cs` | [Completion callbacks](#completion-callbacks) |
| Its own admin routes: usage, origin drain, closing a tenant's sockets | `AdminRoutes.cs` | [Requests that match no endpoint](#requests-that-match-no-endpoint), [Origins and drain](#origins-and-drain) |

## Lifecycle

### Starting and stopping

A standalone server can afford to start everything in its constructor. An embedding application usually cannot,
because it has work to do between building the gateway and opening it to traffic: assigning callbacks, loading
its configuration, or seeding records through `SwitchboardDaemon.Client`. Since 7.1.0 the constructor and the
start are separate steps when the host asks for it with `SwitchboardHostOptions.AutoStart = false`. The sample
builds the daemon, assigns its callbacks, applies its configuration, and only then starts listening:

<!-- example: lifecycle -->
```csharp
SwitchboardHostOptions hostOptions = new SwitchboardHostOptions
{
    AutoStart = false,          // build now, listen at StartAsync
    SeedDefaultAdmin = false,   // no admin/password user, no sbadmin token
    SettingsFilePath = null,    // never read or write sb.json
    SharedStateStore = Options.SharedStateStore   // null: the store named by SharedState.Store
};

SwitchboardDaemon daemon = new SwitchboardDaemon(BuildSettings(), hostOptions);
_Daemon = daemon;
_Admin.Daemon = daemon;

daemon.Callbacks = BuildCallbacks();   // every hook in place before the first byte

List<ConfigurationIssue> warnings = await daemon.ApplyConfigurationAsync(BuildConfiguration(), token).ConfigureAwait(false);
foreach (ConfigurationIssue warning in warnings) Options.Output?.Invoke("configuration warning " + warning.Code + ": " + warning.Message);

await daemon.StartAsync(token).ConfigureAwait(false);
```

With `AutoStart = false` the constructor validates the settings (listeners, the management port, the admin token
rule in [Default administrator and secrets](#default-administrator-and-secrets)), opens the database and creates
its schema, resolves the secret encryption key, seeds the default administrator if asked to, and copies the
settings' origins, endpoints, TCP endpoints, and blocked headers into the database. Then it stops. No socket is
bound, so a client trying the gateway port gets a refused connection, and no background loop runs: no health
checks, no configuration reload polling, no DNS expansion, no analytics flush or sampling, no history writers or
cleanup, no ACME renewal, no shared state store, no telemetry export. `daemon.Client` works, and so does
`daemon.OriginExpansion` (assign its `Resolver` here if you need to). `daemon.TcpProxy`,
`daemon.ManagementService`, `daemon.AnalyticsQuery`, `daemon.AnalyticsSampler`, and `daemon.AnalyticsStorage`
stay null until the start.

`StartAsync` first probes the configured ports again, since another process may have taken one after
construction. Then it does the rest in the order a standalone server does it and marks readiness ready once every
listener is up, so `/_sb/ready` answers 200 from then on. Calls made at the wrong time throw:

| Call | Result |
|---|---|
| `StartAsync` a second time | `InvalidOperationException`; the running daemon is not affected |
| `StartAsync` on a daemon the constructor started (`AutoStart = true`) | `InvalidOperationException` |
| `StartAsync` after `StopAsync` | `InvalidOperationException`; build a new daemon |
| `StartAsync` after `Dispose` | `ObjectDisposedException` |
| `StartAsync` fails (a port cannot bind, the token is cancelled) | The exception is thrown, whatever it started is stopped, and the daemon is disposed |
| `StopAsync` or `Dispose` on a daemon never started | Works; there is nothing to drain |

`StopAsync` reports not ready, keeps serving for `Shutdown.ReadinessGraceMs`, then stops accepting on every
listener, closes [intercepted WebSocket connections](#websocket-interception) with `1001`, waits up to
`Shutdown.DrainTimeoutMs` for requests and TCP connections in flight, and finally delivers the
[completion summaries](#completion-callbacks) still queued, with the same budget. `Dispose` does the same without
the grace period, and works whether or not the daemon was started. Both stop the origin health checks; no probe is
sent after they return. `IsStarted` tells the host which state it is in. `StartAsync` must not run at the same time
as `StopAsync` or `Dispose`.

`Dispose` after `StopAsync` does not drain again, with one exception: a
[TCP session handler](#tcp-session-handlers) still running after the drain. `Dispose` waits for such a session
through the handler's whole exit window, and the graceful close after it, before it stops history, the completion
queue, and the database, so the session still gets its history row and its `TcpSessionSummary`. With a handler that
ignores its token, that can take about 9 seconds.

The old constructor, `new SwitchboardDaemon(settings)`, is unchanged. It is the options constructor with every
option at its default, so it still starts everything before it returns, seeds the default administrator, and
reads and writes `./sb.json`. `Switchboard.Server` uses it.

### Assigning callbacks

`SwitchboardDaemon.Callbacks` can be assigned at any time, and the rule is the same everywhere: the HTTP gateway
(which also handles WebSocket upgrades) and the TCP proxy read the one current instance once per request or
connection, into a local. An assignment applies to requests and connections that start after it. A request
already past that point finishes with the instance it read, so it never sees half of one set and half of
another. Assigning `null` installs an empty `SwitchboardCallbacks`; the property is never null. The TCP proxy
holds the same instance (`daemon.TcpProxy.Callbacks`), set when the proxy is created at the start and again at
every assignment, so TCP session handlers and TCP completion summaries work with `AutoStart = false` too.

Assigning before `StartAsync` is the only way to be sure the first request goes through your code. With
`AutoStart = true` the listeners are already accepting when the constructor returns, so a request can arrive
before your assignment does.

When the daemon starts, it logs a `HookHandlerNotRegistered` warning for every decision handler, WebSocket
interceptor, and TCP session handler key that the configuration names and the callbacks cannot resolve, before
any listener accepts. An assignment after the start checks the new instance again. With `AutoStart = true` the
check runs before your code had a chance to register anything, so expect the warning there; construct with
`AutoStart = false` to make it mean something.

## Host options

`SwitchboardHostOptions` holds nine settings. The defaults reproduce a standalone server exactly, so a host
changes only what it needs. The daemon copies the options when it is constructed; changing the instance afterwards
has no effect.

| Option | Default | What it does |
|---|---|---|
| `AutoStart` | `true` | `false` stops the constructor before anything binds or runs in the background; call `StartAsync` |
| `SeedDefaultAdmin` | `true` | `false` creates no user, no credential, and no bearer token, even in an empty database |
| `PersistGeneratedSecrets` | `true` | `false` keeps a generated `Management.SecretEncryptionKey` in memory instead of writing it into the settings file |
| `SettingsFilePath` | `Constants.SettingsFile` (`./sb.json`) | The one settings file the daemon may read or write; `null` turns every settings-file read and write off |
| `SharedStateStore` | `null` | 7.2.0: an `ISharedStateStore` the host supplies for shared rate limits and learned affinity, instead of the store named by `SharedState.Store`; see [Shared state from the host](#shared-state-from-the-host) |
| `LearnedAffinityStore` | `null` | 7.2.0: a store for learned affinity only; `null` uses `SharedStateStore` when set, else the store named by the settings |
| `SharedStateStoreTimeoutMs` | `500` | 7.2.0: longest time one operation on a host store may take before it counts as a store failure. 50-60,000, clamped |
| `DnsProvider` | `null` | 7.4.0: an `IDnsProvider` for ACME DNS-01 challenges, instead of the provider named by `Acme.Dns.Provider`; see [A DNS provider for ACME DNS-01](#a-dns-provider-for-acme-dns-01) |
| `OnDemandTlsAllowed` | `null` | 7.4.0: a `Func<string, CancellationToken, Task<bool>>` asked before a certificate is issued on demand for a name. It applies in addition to `Certificates.OnDemand.AllowedNames` and `AskUrl`: every configured gate must allow the name. An exception, or no answer within `OnDemand.AskTimeoutMs`, refuses it. Called concurrently. (v7.4.0 never called it; use v7.4.1 or later.) See [CERTIFICATES.md](CERTIFICATES.md) |

`SettingsFilePath = null` is the right choice for a host that builds `SwitchboardSettings` in code. Nothing is
read from or written to a settings file, including a `sb.json` that happens to sit in the working directory. The
management API refuses `PUT /settings` with `409 SettingsFileDisabled` before it changes anything, because the
changes could not survive a restart. `GET /settings` still answers. The origins, endpoints, TCP endpoints, and
blocked headers in the settings object are still copied into the database at construction (that copy reads no
file), so drain, the management API, and the dashboard see them as configuration-file resources: listed,
drainable, and not editable through the API.

A host that keeps a settings file but does not want the daemon writing to it can leave `SettingsFilePath` set and
turn `PersistGeneratedSecrets` off. The only write the daemon then makes to that file is a `PUT /settings` through
the management API.

### Default administrator and secrets

On a first start against an empty database, a standalone server creates user `admin` with password `password` and
a credential with bearer token `sbadmin`, and logs one warning naming them (never the password or the token).
Someone is about to log in to that server, so the account is useful there. Inside another application's process
it is an account nobody asked for with a password everybody knows. Set `SeedDefaultAdmin = false` and no user,
credential, or token is created.

With seeding off, the management API needs a token of its own. `Management.AdminToken` defaults to `sbadmin`, and
the daemon cannot tell a token the host chose from the default it never changed. So when `SeedDefaultAdmin` is
false and `Management.Enable` is true, the constructor refuses to build the daemon unless `AdminToken` is
something other than `sbadmin`. It throws `ManagementConfigurationException` with `Code` `AdminTokenRequired`
before it opens the database or binds anything. Set a token of your own, or turn the management API off as the
sample does if your application has administration of its own.

The secret encryption key (`Management.SecretEncryptionKey`) protects credential tokens and ACME keys stored in the
database. When none is configured and the management API, ACME, or `Certificates` is on, the daemon generates one. With the
defaults it then writes the key into the settings file, if one exists at `SettingsFilePath`, so stored tokens can
still be revealed after a restart. With `PersistGeneratedSecrets = false` or `SettingsFilePath = null` the key lives
only in memory and a warning says so; tokens stored under it cannot be revealed after the process exits. A host
that needs them to survive should generate a key once, keep it in its own secret store, and set
`Management.SecretEncryptionKey` before constructing the daemon.

### Shared state from the host

Shared rate limits (`RateLimit.Scope: Shared`) and [learned affinity](POLICIES.md#learned-affinity) keep their state
in the shared state store. A standalone server builds it from `SharedState.Store` (`Memory`, `Redis`, or
`PepperX`). An application that already runs a shared store of its own (another keyspace selection, a SQL
database, a connection pool it monitors, a cloud key-value service) can hand Switchboard that store instead, by
implementing `ISharedStateStore` and setting `SwitchboardHostOptions.SharedStateStore`. Without it, every replica
of a multi-replica deployment learns on its own, and a stateful session (an MCP `Mcp-Session-Id`, for example) that
lands on another replica reaches the wrong origin. With it, a session opened through one replica is routed to its
origin by every replica. The sample passes `SampleGatewayOptions.SharedStateStore` through in the
[lifecycle](#starting-and-stopping) example above; `SharedStateStoreTimeoutMs` (default 500) bounds each operation.

`LearnedAffinityStore` takes a store for learned affinity only, so a host can keep rate limit counters in one place
and session routes in another. With a host store, `SharedState.Store` and its sub-settings are ignored (one `Info`
log line names the host store), the management API's `GET /settings` reports the store as `host:<Name>`
(`sharedStateStoreInUse`, `learnedAffinityStoreInUse`), and `PUT /settings` still accepts and saves `SharedState`
changes, which take effect only on an instance without a host store (`restartRequiredNote` says so). The dashboard's
settings page shows the same. Startup, `POST /config/validate`, and `ApplyConfigurationAsync` warn
`SharedStateNotShared` by the host store's `IsShared`.

The contract a host store must keep:

| Rule | Detail |
|---|---|
| Atomic operations | Every operation is atomic on its own. No transactions span operations |
| Expiry | A value expires after the time-to-live it was written with. `SetAsync` replaces the value and its time-to-live |
| `SetIfAbsentAsync` | Writes only when the key is absent or expired; returns whether it wrote |
| `IncrementAsync` | A missing counter starts at zero and gets the time-to-live; later increments keep the expiry set when it was created (it is not extended). A value that is not an integer is a failure |
| `DeleteAsync` | Returns whether a value was deleted |
| `RefreshAsync` | 7.4.1, optional. Gives an existing key a new time-to-live and returns whether it existed; must never create the key. The default implementation calls `GetAsync` and then `SetAsync`, which can bring back a key deleted in between, so implement it (Redis `PEXPIRE`) when several instances share the store |
| Thread safety | Called concurrently from many requests and from background writes |
| Eviction | The store may evict any entry at any time; an evicted entry is a miss, never an error |
| Keys and values | Keys are at most 200 characters and contain only digests and identifiers (`rl\|...`, `aff\|...`; client values only as SHA-256 digests). Affinity values are at most 512 characters (an origin identifier, possibly `origin@address`). The daemon adds no key prefix to a host store: a host that shares one keyspace between deployments prefixes keys itself |
| Failures | Throw. The daemon turns any exception into `SharedStateStoreException` and applies the endpoint's fallback (`RateLimit.OnStoreFailure`, `Affinity.LearnedOnStoreFailure`) |
| `Name` | A telemetry label and the `host:<Name>` the management API reports. Sanitized to `[a-z0-9_-]`, at most 32 characters (longer names are cut); empty or other characters become `host` |
| `IsShared` | `true` when other instances see the same state. `false` keeps the `SharedStateNotShared` warning |
| `IsAvailable` | A health signal (`switchboard_shared_state_up`). A store that reports `false` counts as failed for learned affinity with `LocalFallback` or `Reject503` without being asked, and is pinged in the background at most once a second |
| `PingAsync` | Checks the store answers; called at startup and to reconnect |

Timeouts and disposal:

- The daemon wraps a host store for telemetry (spans `{Name} sharedstate.{operation}`, the
  `switchboard_shared_state_*` metrics) and for `SharedStateStoreTimeoutMs`: each operation gets a token linked to
  the caller's that is cancelled after the timeout, and is also awaited with that timeout, so a store that ignores
  its token is still bounded. A timeout or any exception other than the caller's cancellation becomes
  `SharedStateStoreException`, whose message names the store and the operation only: the host's exception and its
  message are not kept, since they could contain a key. A cancelled client is never a store failure. A timed-out
  operation the host store completes later still takes effect (an increment may over-count, as with the built-in
  remote stores). The built-in stores keep their own `TimeoutMs`.
- The daemon never disposes a host store: not on `StopAsync`, `Dispose`, or a failed construction. The host owns its
  lifetime and must keep it usable until `StopAsync` or `Dispose` returns. Two daemons in one process may share one
  host store instance.

A sample implementation over a generic key-value client, from the sample gateway (`IKeyValueClient` stands for
whatever client the host already has; map its calls onto the operations):

<!-- example: host-store-client, host-store -->
```csharp
/// <summary>
/// Stands for the key-value client a host application already runs (a cache cluster, a database, a cloud key-value
/// service). <see cref="KeyValueSharedStateStore"/> maps Switchboard's shared state operations onto it.
/// </summary>
public interface IKeyValueClient
{
    /// <summary>Read a value; null when absent or expired.</summary>
    Task<string?> GetAsync(string key, CancellationToken token);

    /// <summary>Write a value with a time-to-live, replacing any value and expiry.</summary>
    Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken token);

    /// <summary>Write a value with a time-to-live only when the key is absent; true when written.</summary>
    Task<bool> SetIfNotExistsAsync(string key, string value, TimeSpan ttl, CancellationToken token);

    /// <summary>Add to an integer value, creating it at 0 when absent; returns the new value.</summary>
    Task<long> IncrementAsync(string key, long amount, CancellationToken token);

    /// <summary>Set an expiry on a key that has none; true when set.</summary>
    Task<bool> ExpireIfNoExpiryAsync(string key, TimeSpan ttl, CancellationToken token);

    /// <summary>Set the expiry of a key that exists, replacing the one it has; true when set.</summary>
    Task<bool> ExpireAsync(string key, TimeSpan ttl, CancellationToken token);

    /// <summary>Delete a value; true when one was deleted.</summary>
    Task<bool> DeleteAsync(string key, CancellationToken token);

    /// <summary>Check the server answers; throws when it does not.</summary>
    Task PingAsync(CancellationToken token);

    /// <summary>True while the client holds a working connection.</summary>
    bool IsConnected { get; }
}

/// <summary>
/// Switchboard's shared state (shared rate limits, learned affinity) kept in the host's own key-value store. Pass it
/// as <c>SwitchboardHostOptions.SharedStateStore</c>: every replica that uses the same store routes a learned
/// session to the origin that holds it.
/// </summary>
public sealed class KeyValueSharedStateStore : ISharedStateStore
{
    private const string Prefix = "gateway-prod:";   // the daemon adds no prefix to a host store
    private readonly IKeyValueClient _Client;

    /// <summary>Instantiate over the host's client.</summary>
    public KeyValueSharedStateStore(IKeyValueClient client) => _Client = client ?? throw new ArgumentNullException(nameof(client));

    /// <inheritdoc />
    public string Name => "kv";

    /// <inheritdoc />
    public bool IsShared => true;

    /// <inheritdoc />
    public bool IsAvailable => _Client.IsConnected;

    /// <inheritdoc />
    public async Task<bool> PingAsync(CancellationToken token = default)
    {
        try { await _Client.PingAsync(token).ConfigureAwait(false); return true; }
        catch (Exception) when (!token.IsCancellationRequested) { return false; }
    }

    /// <inheritdoc />
    public Task<string?> GetAsync(string key, CancellationToken token = default)
        => _Client.GetAsync(Prefix + key, token);

    /// <inheritdoc />
    public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        => _Client.SetAsync(Prefix + key, value, timeToLive, token);

    /// <inheritdoc />
    public Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        => _Client.ExpireAsync(Prefix + key, timeToLive, token);

    /// <inheritdoc />
    public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        => _Client.SetIfNotExistsAsync(Prefix + key, value, timeToLive, token);

    /// <inheritdoc />
    public async Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
    {
        long value = await _Client.IncrementAsync(Prefix + key, amount, token).ConfigureAwait(false);
        // The expiry is set once, when the counter is created, and never extended. If the client offers an atomic
        // increment with expiry (a script or a transaction), use that instead of two calls.
        await _Client.ExpireIfNoExpiryAsync(Prefix + key, timeToLive, token).ConfigureAwait(false);
        return value;
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string key, CancellationToken token = default)
        => _Client.DeleteAsync(Prefix + key, token);

    /// <summary>Never called by the daemon; the host disposes its client when it shuts down.</summary>
    public void Dispose()
    {
    }
}
```

On each endpoint that learns sessions, set `Affinity.LearnedOnStoreFailure` to `LocalFallback` when the gateway runs
as several replicas: if the store goes down, each replica keeps routing the sessions it served itself. See
[POLICIES.md, Learned affinity](POLICIES.md#learned-affinity) for the three store failure behaviors (and why failing
open is recommended), `LearnedOnOriginUnavailable`, and `LearnedRefreshIntervalSeconds`, which limits the store
writes that restart an entry's lifetime.

### A DNS provider for ACME DNS-01

With `Acme.ChallengeType` `Dns01` (7.4.0), certificates (wildcards included) are validated by publishing TXT
records. Switchboard has Cloudflare, Route 53, RFC 2136, and webhook providers built in; a host whose DNS lives
somewhere else, or that already holds DNS credentials in its own secret store, implements
`Switchboard.Core.Acme.IDnsProvider` and passes it in `SwitchboardHostOptions.DnsProvider`. It is used instead of
`Acme.Dns.Provider`, and `PUT /settings` then does not require a provider in the settings. `GET /acme` reports it
as `host:{Name}`.

<!-- example: dns-provider -->
```csharp
private readonly HttpClient _Http;

/// <summary>
/// Create the provider.
/// </summary>
/// <param name="api">Base URL of the DNS API, for example <c>https://dns.corp.example/v1/</c>.</param>
/// <param name="apiToken">Bearer token for the DNS API, from the host's own secret store.</param>
public CorpDnsProvider(Uri api, string apiToken)
{
    ArgumentNullException.ThrowIfNull(api);
    ArgumentException.ThrowIfNullOrEmpty(apiToken);
    _Http = new HttpClient { BaseAddress = api, Timeout = TimeSpan.FromSeconds(30) };
    _Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
}

/// <summary>
/// Name shown in logs and in <c>GET /acme</c> (as <c>host:corp-dns</c>).
/// </summary>
public string Name => "corp-dns";

/// <summary>
/// Add the value beside any others already at the name (a wildcard and its base name share one name).
/// </summary>
/// <param name="recordName">Full name without the trailing dot, for example <c>_acme-challenge.example.com</c>.</param>
/// <param name="value">TXT value.</param>
/// <param name="token">Cancellation token.</param>
/// <returns>Task.</returns>
public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
{
    using HttpResponseMessage response = await _Http.PostAsJsonAsync("txt", new { name = recordName, value }, token).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
        throw new DnsProviderException("corp-dns refused the TXT record for " + recordName, (int)response.StatusCode);
}

/// <summary>
/// Remove only this value; a value that is already gone is not an error.
/// </summary>
/// <param name="recordName">Record name, as given to <see cref="CreateTxtRecordAsync"/>.</param>
/// <param name="value">TXT value.</param>
/// <param name="token">Cancellation token.</param>
/// <returns>Task.</returns>
public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
{
    using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, "txt")
    {
        Content = JsonContent.Create(new { name = recordName, value })
    };
    using HttpResponseMessage response = await _Http.SendAsync(request, token).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode && (int)response.StatusCode != 404)
        throw new DnsProviderException("corp-dns did not remove the TXT record for " + recordName, (int)response.StatusCode);
}
```

Pass it in the host options (the daemon never disposes it; dispose it after the daemon stops):

<!-- example: dns-provider-host -->
```csharp
/// <summary>
/// Host options that use this provider for every DNS-01 challenge, in place of <c>Acme.Dns.Provider</c>.
/// </summary>
/// <param name="api">Base URL of the DNS API.</param>
/// <param name="apiToken">Bearer token for the DNS API.</param>
/// <returns>Host options for <see cref="SwitchboardDaemon"/>.</returns>
public static SwitchboardHostOptions HostOptions(Uri api, string apiToken)
{
    return new SwitchboardHostOptions { DnsProvider = new CorpDnsProvider(api, apiToken) };
}
```

The provider must be thread safe (renewals and several instances may add values for the same name at once) and
must keep credentials out of exception messages, which are logged and shown in `GET /acme` as `LastError`; throw
`DnsProviderException` for failures with a status code. The daemon never disposes it. After the provider returns,
Switchboard still waits for the record to be visible on the zone's name servers (or `Acme.Dns.Resolvers`) unless
`Acme.Dns.SkipPropagationCheck` is set. `DnsChallengeProvider` (an `IAcmeChallengeProvider`) wraps any
`IDnsProvider` with that wait and the CNAME following, for a host that drives `AcmeClient` itself.

## Configuration in code

### Settings and an in-memory store

A host that owns its configuration usually has no use for a database server, or even a database file. Setting the
SQLite filename to `:memory:` (`DatabaseSettings.InMemoryFilename`) keeps everything in memory. The sample also
turns off the management API, every kind of history, analytics, and the log file:

<!-- example: settings -->
```csharp
private SwitchboardSettings BuildSettings()
{
    SwitchboardSettings settings = new SwitchboardSettings();

    settings.Listeners.Http.Add(new HttpListenerSettings("gateway", "127.0.0.1", Options.GatewayHttpPort));
    settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = "gateway-tcp", IpAddress = "127.0.0.1", Port = Options.GatewayTcpPort });

    settings.Database.Type = DatabaseTypeEnum.Sqlite;
    settings.Database.Filename = DatabaseSettings.InMemoryFilename;   // private to this daemon, gone when it is disposed

    settings.Management.Enable = false;          // AdminRoutes serves what this host needs
    settings.RequestHistory.Enable = false;      // the completion callbacks keep the usage records
    settings.TcpSessionHistory.Enable = false;
    settings.ManagementHistory.Enable = false;
    settings.Analytics.Enable = false;

    settings.Logging.ConsoleLogging = Options.ConsoleLogging;
    settings.Logging.MinimumSeverity = 2;        // warnings and up
    settings.Logging.LogDirectory = "";
    settings.Logging.LogFilename = "";           // no log file: nothing is written to disk
    return settings;
}
```

A connection string with `Data Source=:memory:` works the same way. Each daemon gets a private database of its own
(named `sb-` and a GUID), opened at construction and held open until `Dispose`, so two daemons in one process never
see each other's rows, and nothing survives the daemon. That covers more than origins and endpoints: users,
credentials, request and TCP session history, and analytics all live there too, and all of it takes memory.
Request history with bodies grows with traffic until retention trims it, so a host that does not read history
should turn it off. The daemon logs the in-memory choice when it starts, as a warning when the management API is
on, because changes made through the API look saved and are gone at the next start. PostgreSQL has no in-memory
mode; the setting applies to SQLite only. `:memory:` is recognized in any case and with white space around it.

Listeners stay in the settings: they are bound once, at the start, and a change needs a new daemon.

### Applying a configuration

`ApplyConfigurationAsync` replaces the running origins, endpoints, TCP endpoints, and blocked headers with a
`SwitchboardConfiguration` built in code. The types are the ones `SwitchboardSettings` uses
(`SwitchboardConfiguration.FromSettings` copies the four lists from a settings object). The sample's configuration
has one HTTP endpoint whose `Hooks` policy names the decision handler, opts one route in to body buffering, and
names the WebSocket interceptor, plus a TCP endpoint whose `Handler` names the TCP session handler:

<!-- example: configuration -->
```csharp
private SwitchboardConfiguration BuildConfiguration()
{
    ApiEndpoint api = new ApiEndpoint
    {
        Identifier = ApiEndpointId,
        Name = "Tenant API",
        OriginServers = new List<string> { ApiOriginId },
        Unauthenticated = new ApiEndpointGroup
        {
            ParameterizedUrls = new Dictionary<string, List<string>>
            {
                { "GET", new List<string> { "/v1/projects/{project}", "/v1/projects/{project}/events", "/v1/projects/{project}/feed", "/v1/projects/{project}/socket" } },
                { "POST", new List<string> { "/v1/search" } },
                { "PUT", new List<string> { "/v1/projects/{project}/blobs/{name}" } }
            }
        }
    };

    api.Hooks.DecisionHandler = TenantGate.HandlerKey;
    api.Hooks.DecisionBodyLimitBytes = 64 * 1024;   // read JSON bodies up to 64 KiB for the hook...
    api.Hooks.DecisionBodyRoutes = new Dictionary<string, List<string>> { { "POST", new List<string> { "/v1/search" } } };   // ...on this route only
    api.Hooks.RequestBodyFilter = true;   // the decision may ask for BlobDigestFilter...
    api.Hooks.RequestBodyFilterRoutes = new Dictionary<string, List<string>> { { "PUT", new List<string> { "/v1/projects/{project}/blobs/{name}" } } };   // ...on uploads only
    api.Hooks.WebSocketInterceptor = ProjectSocketInterceptorFactory.Key;
    api.Hooks.WebSocketMaxMessageBytes = 64 * 1024;

    TcpEndpoint tcp = new TcpEndpoint
    {
        Identifier = "tenant-tcp",
        Name = "Tenant TCP",
        Listener = "gateway-tcp",
        OriginServers = new List<string> { TcpOriginId },
        Handler = PasswordGateFactory.Key
    };

    return new SwitchboardConfiguration
    {
        Origins = new List<OriginServer>
        {
            Origin(ApiOriginId, OriginTypeEnum.Http, Options.OriginHttpPort),
            Origin(TcpOriginId, OriginTypeEnum.Tcp, Options.OriginTcpPort)
        },
        Endpoints = new List<ApiEndpoint> { api },
        TcpEndpoints = new List<TcpEndpoint> { tcp }
    };
}
```

The configuration is always the whole set. An apply does not merge: every origin, endpoint, TCP endpoint, and
blocked header that is not in it is removed, including ones created earlier through the management API.

Validation comes first, with the checks behind `POST /config/validate` (`OriginNotFound`, `NoRoutes`,
`InvalidRoutePattern`, `InvalidEndpointPolicy`, `InvalidOriginPolicy`, the TCP endpoint and listener codes, and the
rest) plus three that the API reports one resource at a time: `IdentifierRequired`, `DuplicateIdentifier`, and
`InvalidRewritePattern`. Any error throws `SwitchboardConfigurationException` before a single row is written; its
`Issues` list every problem with its code, message, and the endpoint, origin, or listener involved. Warnings, such
as `DuplicateOriginAddress` or `HookHandlerNotRegistered` for a key the current `Callbacks` cannot resolve, do not
stop the apply. They are logged and returned, and match what `POST /config/validate` reports for the same
configuration. Assign the callbacks before applying, as the sample does, so the hook check sees them.

To check a whole settings object before constructing a daemon (7.4.0), call
`SwitchboardSettingsValidator.Validate(settings, callbacks)`. It runs the same checks on the settings' origins,
endpoints, and TCP endpoints, plus the listener and management port rules, the global policies `PUT /settings`
refuses (`InvalidGlobalPolicy`, `InvalidAcmeSettings`), the `Scripting` section (7.5.0), and the deprecated sections (`DeprecatedSetting` warnings,
applied to the object as startup applies them). It binds no port, probes none, and opens no database; the standalone
server's `validate` command is built on it.

Endpoint `Match` expressions (7.4.0, `MatchExpression` with `All`, `Any`, `Not`, and `Condition`) are evaluated by
`MatchExpressionEvaluator.Evaluate(expression, facts)`; an application can call it too, with a `RequestFacts` it
builds (for example from a decision hook's context). Validate them with `PolicyValidator.ValidateMatchExpression`.

When the configuration is valid, the database rows are replaced in one transaction and the running configuration
follows in the same step, under the lock the background reload also takes, so a reload a moment later never
brings back something the apply removed. Applied resources count as the host's own, exactly like resources from a
settings file: the management API and the dashboard list them with `Source` `SettingsFile` and refuse to change or
delete them (`409`), and drain and undrain still work on them.

An origin whose identifier was already running keeps its runtime object. Its health, ejection state, drain, DNS
instances, and the requests in flight on it carry over, and its new settings apply to that same object. A new
origin starts unhealthy and takes traffic after its first passing health check, as it would at startup. To move
traffic onto a new origin with no gap, apply it first, wait until `daemon.Origins.List()` shows it healthy, then
apply again with the endpoints pointing at it.

One warning means something different. If the configuration was committed but the reload that makes it live
failed (the database became unreachable for a moment, for example), `ApplyConfigurationAsync` does not throw and
does not undo the commit. It logs the failure and returns a warning with code `ConfigurationReloadPending`
(`SwitchboardDaemon.ConfigurationReloadPendingCode`), and the next reload, the periodic poll or
`ReloadConfigurationAsync`, makes the committed configuration live. If your application needs the new
configuration serving before it goes on, look for that code in the warnings and call `ReloadConfigurationAsync` to
retry at once.

`ApplyConfigurationAsync` works before `StartAsync`, which is the natural place to load a configuration; health
checks begin once the daemon starts. `ReloadConfigurationAsync` reads the stored configuration at once instead of
at the next poll, for a host that changed rows some other way. Both are thread safe and run one at a time.

### History and analytics switched off

With `RequestHistory`, `TcpSessionHistory`, `ManagementHistory`, and `Analytics` all disabled, the daemon writes no
history or analytics rows and runs none of their background loops: no history writers or retention cleanup, no
analytics flush, janitor, or gauge sampling, and no storage measurement. A host that turns one of them on later
through `PUT /settings` gets its loops started then. A kind that was off at startup also gets no retention
cleanup until it is switched on, so rows an earlier run left behind stay until then.

An in-memory daemon with `SettingsFilePath = null`, an empty `Logging.LogDirectory` and `Logging.LogFilename`, and these four off writes
nothing to disk at all. The sample is such a daemon.

## Callbacks and handler keys

Configuration never holds code. An endpoint or TCP endpoint names a handler by key, and the application registers
the code under that key on `SwitchboardDaemon.Callbacks`. That way the same configuration works in a standalone
server and an embedded one, and the management API and dashboard can show (read only) which handler an endpoint
uses. These are the sample's callbacks:

<!-- example: callbacks -->
```csharp
private SwitchboardCallbacks BuildCallbacks()
{
    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
    callbacks.HookTimeoutMs = 5000;
    callbacks.DecisionHandlers[TenantGate.HandlerKey] = _Gate.DecideAsync;
    callbacks.ResponseTransforms[TenantGate.HandlerKey] = TenantResponseTransforms.TransformResponseAsync;
    callbacks.EventTransforms[TenantGate.HandlerKey] = TenantResponseTransforms.TransformEventAsync;
    callbacks.ChunkTransforms[TenantGate.HandlerKey] = TenantResponseTransforms.TransformChunkAsync;
    callbacks.RequestBodyFilters[TenantGate.HandlerKey] = BlobDigestFilter.Create;
    callbacks.DecideRequest = _Admin.HandleAsync;   // no key: requests that match no endpoint...
    callbacks.DecideUnmatchedRequests = true;       // ...are handed to it, and AdminRoutes answers /admin/...
    callbacks.WebSocketInterceptors[ProjectSocketInterceptorFactory.Key] = new ProjectSocketInterceptorFactory();
    callbacks.TcpSessionHandlers[PasswordGateFactory.Key] = new PasswordGateFactory();
    callbacks.RequestCompleted = Usage.OnRequestCompleted;
    callbacks.TcpSessionCompleted = Usage.OnTcpSessionCompleted;
    return callbacks;
}
```

Every member is optional. With none assigned, Switchboard behaves exactly like the standalone server.

| Member | Type | Default | Purpose |
|---|---|---|---|
| `AuthenticateAndAuthorize` | `Func<HttpContextBase, Task<AuthContext>>` | `null` | The legacy authentication callback, for routes in an endpoint's `Authenticated` group. Unchanged since 7.0 |
| `LegacyDenialStatus` | `LegacyDenialStatusEnum` | `AlwaysUnauthorized` | How a denial from `AuthenticateAndAuthorize` is answered; see [Telling 401 from 403](#telling-401-from-403-in-the-legacy-callback) |
| `DecideRequest` | `Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>` | `null` | The [decision hook](#the-decision-hook), for endpoints whose `Hooks.DecisionHandler` names a key with no `DecisionHandlers` entry, and for unmatched requests |
| `DecisionHandlers` | `IDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>>` | empty | Decision hooks by key (v7.2.0); the entry under an endpoint's `Hooks.DecisionHandler` runs instead of `DecideRequest` |
| `DecideUnmatchedRequests` | bool | `false` | Also hand requests that match no endpoint to `DecideRequest` |
| `TransformResponse` | `Func<GatewayResponseContext, CancellationToken, Task>` | `null` | The [response transform](#response-transforms) for `HeadersOnly` and `Buffered` decisions, and the head of an `EventStream` response, for keys with no `ResponseTransforms` entry |
| `ResponseTransforms` | `IDictionary<string, Func<GatewayResponseContext, CancellationToken, Task>>` | empty | Response transforms by key (v7.2.0); the entry under the endpoint's key is used instead of `TransformResponse` |
| `TransformEvent` | `Func<GatewayEventStreamContext, CancellationToken, Task>` | `null` | The [event transform](#transforming-server-sent-events), once per server-sent event of an `EventStream` decision, for keys with no `EventTransforms` entry |
| `EventTransforms` | `IDictionary<string, Func<GatewayEventStreamContext, CancellationToken, Task>>` | empty | Event transforms by key (v7.2.0); the entry under the endpoint's key is used instead of `TransformEvent` |
| `TransformChunk` | `Func<GatewayResponseChunkContext, CancellationToken, Task>` | `null` | The [chunk transform](#transforming-a-streamed-body) (v7.2.0), once per chunk or line of a `Stream` decision, for keys with no `ChunkTransforms` entry |
| `ChunkTransforms` | `IDictionary<string, Func<GatewayResponseChunkContext, CancellationToken, Task>>` | empty | Chunk transforms by key (v7.2.0); the entry under the endpoint's key is used instead of `TransformChunk` |
| `FilterRequestBody` | `Func<GatewayRequestBodyContext, Stream, Stream>` | `null` | The [request body filter](#request-body-filters) (7.3.0), for decisions that set `RequestBodyFilterMode`, for keys with no `RequestBodyFilters` entry |
| `RequestBodyFilters` | `IDictionary<string, Func<GatewayRequestBodyContext, Stream, Stream>>` | empty | Request body filters by key (7.3.0); the entry under the endpoint's key is used instead of `FilterRequestBody` |
| `HookTimeoutMs` | int | `5000` | Time the decision hook gets per request (an endpoint can override it), a WebSocket interceptor per message, the response transform per response, the event transform per event, the chunk transform per chunk or line, and the request body filter per body already in memory; 100 to 60,000, clamped |
| `WebSocketInterceptors` | `IDictionary<string, IWebSocketInterceptorFactory>` | empty | [WebSocket interceptor](#websocket-interception) factories by key, for endpoints whose `Hooks.WebSocketInterceptor` names the key |
| `TcpSessionHandlers` | `IDictionary<string, ITcpSessionHandlerFactory>` | empty | [TCP session handler](#tcp-session-handlers) factories by key, for TCP endpoints whose `Handler` names the key |
| `RequestCompleted` | `Action<GatewayRequestSummary>` | `null` | Called once per HTTP request after it ended; see [Completion callbacks](#completion-callbacks) |
| `TcpSessionCompleted` | `Action<TcpSessionSummary>` | `null` | Called once per TCP connection after it closed |
| `CompletionQueueCapacity` | int | `10000` | Summaries that may wait for the two completion callbacks; 100 to 1,000,000 |

The dictionaries are thread safe with case-sensitive keys, so entries can be added, replaced, and removed while
the gateway runs; each request reads its decision hook once, each accepted decision reads its transforms once, and
each upgrade or connection reads its factory once, so a change applies to the next one. Every key, in
`Hooks.DecisionHandler`, `Hooks.WebSocketInterceptor`, or a TCP endpoint's `Handler`, is 1 to 64 ASCII letters,
digits, `_`, `-`, `.`, or `:`, case-sensitive (`InvalidEndpointPolicy` or `TcpEndpointHandlerInvalid` otherwise).
The full `Hooks` policy is in [POLICIES.md, Hooks](POLICIES.md#hooks).

An endpoint's `Hooks.DecisionHandler` key selects its delegates, each resolved the same way: the entry under the
key in `DecisionHandlers`, `ResponseTransforms`, `EventTransforms`, `ChunkTransforms`, or `RequestBodyFilters` when
there is one, else the single delegate (`DecideRequest`, `TransformResponse`, `TransformEvent`, `TransformChunk`, or
`FilterRequestBody`). So an application with several policies registers one
delegate per key and writes no dispatcher of its own, while one that prefers a single delegate still reads the key
from `GatewayDecisionContext.HandlerKey` (or `GatewayResponseContext.HandlerKey`) and switches on it. The two styles
mix: the sample registers its tenant policy by key and keeps `DecideRequest` for requests that match no endpoint,
which have no key and only ever reach `DecideRequest`. Because `DecideRequest` also serves any key without an entry,
the sample's `AdminRoutes.HandleAsync` refuses every request that matched an endpoint:

<!-- example: decision-fallback -->
```csharp
// DecideRequest also runs for an endpoint whose key has no DecisionHandlers entry: fail closed there.
if (ctx.EndpointId != null) return Error(503, "no handler registered for " + ctx.HandlerKey);
```

A key nobody registered fails closed. An endpoint whose `DecisionHandler` has neither a `DecisionHandlers` entry
nor a `DecideRequest` answers `503`; a
WebSocket upgrade whose interceptor key has no factory gets `503` before the origin is contacted; a TCP connection
whose handler key has no factory is reset at accept. This is also what happens when a standalone server loads a
configuration written for an embedded one. Switchboard reports each such key as `HookHandlerNotRegistered`: in a
warning at the start and at every later `Callbacks` assignment, from `ApplyConfigurationAsync` and
`POST /config/validate`, and on the dashboard overview. Endpoints that name no key never call a hook and cost
nothing extra per request.

## The request pipeline and its hook points

An HTTP request goes through these steps in order, and the first step that answers ends it. The hook points are
in bold. The full table, with every policy and the status code each one answers, is
[POLICIES.md, Request evaluation order](POLICIES.md#request-evaluation-order).

| # | Step | Hook point |
|---|---|---|
| 1 | Client address, scheme, and host resolved (`Forwarding.TrustedProxies`) | |
| 2 | `OPTIONS`: a CORS preflight is answered from the CORS policy | None. Switchboard's own preflight answers never reach a hook; proxied `OPTIONS` requests do |
| 3 | Endpoint match | **`DecideRequest`** for a request that matches nothing, with `DecideUnmatchedRequests` |
| 4 | IP filter, maintenance, HTTP/1.0 block | |
| 5 | Authentication, on routes in the endpoint's `Authenticated` group: built-in API key, JWT, Basic, and forward authentication (7.4.0), then | **`AuthenticateAndAuthorize`** |
| 6 | Request body read for the hook (`Hooks.DecisionBodyLimitBytes`), decoded when `Compression.DecompressRequests` applies | |
| 7 | Decision, on every route of an endpoint whose `Hooks.DecisionHandler` names a key | **`DecideRequest`** |
| 8 | Rate limit and body size limit; an endpoint `Action` of `Respond` or `Redirect` answers here (7.4.0); otherwise request decompression, body filter, affinity cookie | **`RequestBodyFilters`** (7.3.0) on a body already in memory, when the decision asked for a filter |
| 9 | WebSocket upgrade: tunnel to the origin | **`WebSocketInterceptors`**: the factory after the `101`, then the interceptor per message |
| 10 | Response cache lookup | Skipped when the decision asks for a response transform |
| 11 | Origin selection and the per-origin concurrency limit | |
| 12 | Forwarded request: `RewriteUrls`, then the decision's `RewritePath` and `RewriteQuery`; request header rules, then the decision's header changes (blocked headers always win); the decision's replacement body | |
| 13 | Proxy, with timeouts and retries | **`RequestBodyFilters`** (7.3.0) on a streamed body, as it is sent |
| 14 | `ResponseRules` (7.4.0) on the final origin response; when none replaces it, the response transform | **`TransformResponse`**, and **`TransformEvent`** per server-sent event |
| 15 | Decoration (`x-sb-*`, CORS, `RateLimit-*`, affinity cookie, response header rules), then compression | |
| 16 | Request history, metrics, analytics | |
| 17 | Summary queued for the completion callback, which runs later off the request path | **`RequestCompleted`** |

A TCP connection takes a shorter path: the listener accepts it (refusing the excess over `MaxConnections`), reads
the load balancer's PROXY v2 header when the listener accepts one, finds the TCP endpoint, applies its
`IpFilter`, and then either relays bytes to an origin or, when the endpoint names a `Handler`, hands the
connection to the **`TcpSessionHandlers`** factory and its handler. When the connection closes, its session
record is written and a summary is queued for **`TcpSessionCompleted`**.

A few consequences of this order are worth keeping in mind:

- A request that IP filtering, maintenance, or authentication refuses never reaches the decision hook, and a
  request the hook answers never counts against the rate limit.
- The decision hook runs before rate limiting, so an `Identity` it returns is the key for `AuthIdentity` rate
  limits, sticky affinity, pinning rules, and the `{identity}` template variable.
- A body read for the hook is read, and decoded, before rate limiting, so decoding errors (`400`, `413`) come
  before the rate limit on those requests. The `MaxRequestBodySize` check stays after it, but the hook never
  reads a body whose declared length is over that limit.
- A response transform runs before decoration, so it cannot remove `x-sb-*`, CORS, `RateLimit-*`, or the
  affinity cookie, and response header rules and compression apply to what it returns.

## The decision hook

`DecideRequest` is where an embedding application authenticates, resolves the caller (an account, a tenant, a
project), authorizes, and rewrites. It sees which endpoint matched, can answer with any status, and can change the
request before it leaves. The sample's hook starts by sending unmatched requests to its admin routes, then turns
the bearer token into a tenant and refuses what it must:

<!-- example: decision-authenticate -->
```csharp
// Browsers cannot set headers on a WebSocket, so an upgrade may carry the token as ?access_token=.
string? presented = TenantDirectory.BearerToken(ctx.Headers) ?? (ctx.IsWebSocketUpgrade ? ctx.Query["access_token"] : null);
Tenant? tenant = TenantDirectory.FindByToken(presented);
if (tenant == null)
{
    NameValueCollection challenge = new NameValueCollection { { "WWW-Authenticate", "Bearer" } };
    return Task.FromResult(GatewayDecision.Respond(401, "application/json", "{\"error\":\"missing or unknown token\"}", challenge));
}

if (tenant.Suspended) return Task.FromResult(Refuse(tenant, 403, "tenant suspended"));
```

### What the hook sees

`GatewayDecisionContext` is a plain object, safe to keep after the call and serializable to JSON.

| Property | Meaning |
|---|---|
| `RequestId` | Switchboard's request ID, also sent as `x-sb-request-id` |
| `TraceId` | W3C trace ID, or null when tracing is off |
| `ListenerId` | ID of the HTTP listener that received the request |
| `EndpointId`, `HandlerKey` | The matched endpoint and its handler key; null for an [unmatched request](#requests-that-match-no-endpoint) |
| `RouteParameters` | Route parameter values, such as `project` for `/v1/projects/{project}` |
| `Method`, `Path`, `QueryString`, `Query` | The request as received, before any rewrite; `QueryString` has no leading `?` |
| `Headers` | The request headers. A copy: changing it changes nothing. It holds credentials, so never log it |
| `ClientIp`, `PeerIp`, `PeerTrusted` | The client address resolved through trusted proxies, the connecting peer, and whether that peer is trusted |
| `Scheme`, `Host`, `HttpVersion` | Client-facing scheme and host, and the client's HTTP version |
| `ContentLength` | Declared body length, or -1 |
| `IsWebSocketUpgrade`, `IsGrpc` | Request kind |
| `PreservePathDotSegments` | True when the endpoint sets `PreservePathDotSegments` (v7.2.0): the path goes to the origin as received, and `RewritePath` may contain `.` and `..` segments |
| `BodyState`, `Body` | `None`, `Buffered`, `Streamed`, `TooLarge`, or `OverBudget` (7.2.0); `Body` holds the bytes only when `Buffered`. See [Request bodies](#request-bodies) |
| `LegacyAuth` | The allowed result of authentication on `Authenticated` routes, otherwise null |

The cancellation token is the request's, linked to the timeout. Pass it to any I/O the hook does.

### What the hook returns

A `GatewayDecision` is either `Respond` or `Continue`.

`GatewayDecision.Respond(status, contentType, body, headers)` answers the request without contacting an origin.
The status can be anything from 200 to 599, so a hook can serve a whole route itself as well as refuse one.
Switchboard still adds `x-sb-request-id`, the CORS headers of the endpoint's policy, the endpoint's response header
rules, and compression. Header names in `headers` must be valid and cannot be `Content-Type` (use the
`contentType` argument), framing headers, or hop-by-hop headers. The answer is recorded in request history and in
analytics with response source `Hook`. For a WebSocket upgrade, `Respond` refuses the upgrade.

`GatewayDecision.Continue()` lets the request go on, and can change it on the way. The sample builds every
`Continue` from one helper, and every refusal from another so that the refusal still counts against the tenant:

<!-- example: decision-helpers -->
```csharp
private static GatewayDecision Refuse(Tenant tenant, int status, string error)
{
    GatewayDecision refusal = GatewayDecision.Respond(status, "application/json", "{\"error\":\"" + error + "\"}");
    refusal.State = tenant;   // the completion callback counts the refusal against the tenant
    return refusal;
}

private static GatewayDecision ContinueFor(Tenant tenant)
{
    GatewayDecision decision = GatewayDecision.Continue();
    decision.Identity = tenant.Id;                  // rate limits, affinity, and the completion summary key on it
    decision.State = tenant;                        // handed to the transforms, the interceptor, and RequestCompleted
    decision.AddHistoryTag("tenant", tenant.Id);
    decision.RemoveHeader("Authorization");         // the origin never sees the tenant's token
    decision.SetHeader("X-Tenant-Id", tenant.Id);
    return decision;
}
```

| Member | Effect |
|---|---|
| `RewritePath` | Path sent to the origin, applied after `RewriteUrls` and on every retry. Absolute, without `?`, `#`, control characters, or `.` and `..` segments (checked after decoding). On an endpoint with `PreservePathDotSegments` (v7.2.0) `.` and `..` segments are allowed and reach the origin as written; the other rules still apply (see [POLICIES.md](POLICIES.md#dot-segments-in-paths-preservepathdotsegments)) |
| `RewriteQuery` | Query sent to the origin, with or without a leading `?`; an empty string removes it. A stripped API key query parameter stays stripped |
| `ReplaceBody(body, contentType)` | A new request body for the origin, sent on every attempt with its own `Content-Length`. Only a `Buffered` body can be replaced; see [Request bodies](#request-bodies) |
| `RequestBodyFilterMode` | 7.3.0: `Inspect` or `Transform` runs the endpoint's [request body filter](#request-body-filters) over the body as it is forwarded. Needs `Hooks.RequestBodyFilter`; cannot be combined with `ReplaceBody` |
| `SetHeaders`, `RemoveHeaders` (`SetHeader`, `RemoveHeader`) | Request headers for the origin. Removes run first, then sets, after the endpoint's request header rules. `Host` and the framing and hop-by-hop headers cannot be set; a header on the blocked headers list is never sent |
| `Identity`, `Claims` | Replace the authenticated identity for `AuthIdentity` rate limits, sticky affinity, pinning, the `{identity}` template variable, and the auth context header. Up to 1,024 characters. The request counts as authenticated in history |
| `ResponseMode`, `ResponseBufferLimitBytes`, `OnUnbufferableResponse` | Ask for a [response transform](#response-transforms) of the origin's response |
| `CacheVaryKey` | Cache partition for a request the decision rewrites (1 to 256 characters, no control characters). Without it, a decision that sets `RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`, `ReplaceBody`, or `RequestBodyFilterMode` bypasses the cache; see [Caching and compression](#caching-and-compression) |

Both kinds can also carry:

- `State`, any object. Switchboard never serializes, logs, or stores it. The response transforms, the WebSocket
  interceptor's factory, and the completion callback for the same request receive it unchanged, so the hook
  resolves the caller once.
- `HistoryTags` (`AddHistoryTag`), up to 8 pairs stored with the request's history record. Keys are 1 to 32
  letters, digits, `_`, `.`, or `-`; values are at most 128 characters. They are searchable with
  `GET /history?tags=tenant:acme` ([REST_API.md](REST_API.md#list-request-history)) and in the dashboard, and the
  completion summary carries them whether or not history keeps the request.
- `CaptureBodies = false`, which keeps this request's bodies out of history even when the endpoint captures them.
  Use it for requests that carry personal data.

The rest of the sample's hook maps the route's public project name to the internal one, picks the response
transform each kind of route needs, and rewrites a WebSocket upgrade to the origin's socket path with the internal
name in the query (which also drops an `access_token` a browser had to put there):

<!-- example: decision-rewrite -->
```csharp
private static GatewayDecision DecideProject(GatewayDecisionContext ctx, Tenant tenant)
{
    string? internalName = tenant.ToInternal(ctx.RouteParameters["project"]);
    if (internalName == null) return Refuse(tenant, 404, "no such project");

    GatewayDecision decision = ContinueFor(tenant);
    if (ctx.IsWebSocketUpgrade)
    {
        // GET /v1/projects/images/socket becomes GET /socket?project=p-7f3a91 (the new query also drops an
        // access_token); the interceptor takes over after the 101.
        decision.RewritePath = "/socket";
        decision.RewriteQuery = "project=" + internalName;
    }
    else if (ctx.Path.EndsWith("/events", StringComparison.Ordinal))
    {
        decision.RewritePath = "/projects/" + internalName + "/events";
        decision.ResponseMode = GatewayResponseModeEnum.EventStream;
    }
    else if (ctx.Path.EndsWith("/feed", StringComparison.Ordinal))
    {
        decision.RewritePath = "/projects/" + internalName + "/feed";
        ChooseByContentType(decision);
    }
    else
    {
        decision.RewritePath = "/projects/" + internalName;
        decision.ResponseMode = GatewayResponseModeEnum.Buffered;
        decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;   // never leak an untransformed body
    }
    return decision;
}
```

The origin sees `GET /projects/p-7f3a91` with `X-Tenant-Id: acme` and without the tenant's token. A suspended
tenant gets the 403 and nothing reaches the origin.

### Requests that match no endpoint

With `DecideUnmatchedRequests = true`, a request that matches no endpoint goes to `DecideRequest` with
`EndpointId` and `HandlerKey` null. `Respond` answers it, which lets the application serve paths it owns.
`Continue()` falls through to the usual 400 (or the 404 that points at the management port). Rewrites, identity,
and headers on that `Continue` are ignored, since there is no origin to send them to.

The sample uses this for its own administration routes under `/admin/`, which stand in for the management API it
turned off: usage counters, the origin list, drain and undrain, and closing a tenant's WebSocket connections
([`AdminRoutes.cs`](../src/SampleGateway/AdminRoutes.cs)). They answer inside the hook, so they share its
timeout; keep such routes short, as the sample does by bounding its waits.

### Telling 401 from 403 in the legacy callback

`AuthenticateAndAuthorize` returns both an authentication and an authorization result. **To deny a request, set both
`Authentication.Result` and `Authorization.Result` to something other than `Success`.** Both start as `Success`, and by
default a request is allowed when either one is `Success`, so a callback that denies only one of them lets the request
through. A denial is answered 401. With `LegacyDenialStatus = LegacyDenialStatusEnum.DistinguishForbidden`, a result whose
authentication succeeded and whose authorization was denied is answered 403 `Forbidden` instead of being
allowed. Failed authentication still needs both results set. When an endpoint has both the legacy callback (on an `Authenticated` route) and a decision handler, the legacy
callback runs first, a denial ends the request, and the hook sees the allowed result in `LegacyAuth`.

### Decision failures

The hook fails closed, so a broken hook never lets a request through.

| What happened | Response | `switchboard_hook_errors_total` reason |
|---|---|---|
| The hook threw | `500` `InternalError` | `exception` |
| The hook returned null, or a decision that failed validation | `500` `InternalError` | `invalid_decision` |
| The decision asked for a transform whose delegate is not assigned | `500` `InternalError`, before the origin is contacted | `invalid_decision` |
| The hook ran past its timeout (`Hooks.DecisionTimeoutMs`, else `HookTimeoutMs`) | `504` `GatewayTimeout` | `timeout` |
| The endpoint names a handler with no `DecisionHandlers` entry and `DecideRequest` is unassigned | `503` `ServiceUnavailable` | `not_registered` |
| The client went away while the hook ran | Nothing reaches the client. The hook's token is cancelled and the request ends as a client disconnect: `499` in history and analytics, `ErrorCategory` `client_disconnected` in the summary | none; outcome `cancelled`, not counted as an error |

The error bodies use the gateway's error templates. The log line names the request ID and endpoint, plus the
exception type or the names of the decision members that failed validation. It never includes headers, the body,
the state, the values in the decision, or the exception message, which could hold any of them.

## Request bodies

Bodies stream past the hook unless the endpoint asks for them. JSON-RPC calls, GraphQL operations, search
queries, and batch commands are small, and their body decides what the request does; uploads are not small. So an
endpoint opts in with `Hooks.DecisionBodyLimitBytes` (up to 256 MiB since 7.2.0, 16 MiB before), and can name the routes it applies to with
`Hooks.DecisionBodyRoutes` in the endpoint route syntax (empty covers every route). The sample buffers up to
64 KiB on `POST /v1/search` only, as its [configuration](#applying-a-configuration) shows. The hook then sees one of
these:

| `BodyState` | Meaning |
|---|---|
| `None` | No body |
| `Buffered` | The body is in `Body`. Its `Content-Length` (or, with `Hooks.DecisionBodyBufferUnknownLength`, the whole chunked body) was within the limit and within `MaxRequestBodySize` |
| `TooLarge` | The body is over the limit, or over `MaxRequestBodySize`. Nothing more was read; the request streams on, or gets `413` when over `MaxRequestBodySize` |
| `Streamed` | No limit set, a route outside `DecisionBodyRoutes`, a chunked upload without `Hooks.DecisionBodyBufferUnknownLength`, a WebSocket upgrade, or gRPC (never buffered). Nothing was read |
| `OverBudget` | The process-wide hook buffer budget (`SwitchboardSettings.HookBuffers.MaxTotalBytes`) could not hold the body. Nothing more was read; the request streams on like `TooLarge` (7.2.0) |

The hook decides what a `TooLarge`, `OverBudget`, or `Streamed` body means: `Continue()` streams it as usual and
`Respond(413, ...)` refuses it. For `OverBudget`, `Respond(503, ...)` with a `Retry-After` header tells the client
to come back when memory is free. Switchboard never reads such a body before the hook returns, so a 1 GiB upload on
an endpoint with a 64 KiB limit streams exactly as it would without a hook. The sample's search route refuses both,
then rewrites the project name inside the JSON:

<!-- example: decision-body -->
```csharp
private static GatewayDecision DecideSearch(GatewayDecisionContext ctx, Tenant tenant)
{
    if (ctx.BodyState == GatewayBodyStateEnum.TooLarge)
        return Refuse(tenant, 413, "search body too large");
    if (ctx.BodyState != GatewayBodyStateEnum.Buffered)
        return Refuse(tenant, 400, "send a JSON body with a Content-Length");

    JsonObject? search = JsonNames.TryParse(Encoding.UTF8.GetString(ctx.Body.Span)) as JsonObject;
    if (search == null) return Refuse(tenant, 400, "the body is not a JSON object");

    if (!JsonNames.RenameProperty(search, "project", "project", tenant.ToInternal))
        return Refuse(tenant, 404, "no such project");

    GatewayDecision decision = ContinueFor(tenant);
    decision.RewritePath = "/search";
    decision.ReplaceBody(Encoding.UTF8.GetBytes(search.ToJsonString()), "application/json");
    decision.CaptureBodies = false;   // search terms stay out of request history
    decision.ResponseMode = GatewayResponseModeEnum.Buffered;
    decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
    return decision;
}
```

The origin receives `{"project":"p-7f3a91","query":"cats"}` with a `Content-Length` that matches. Things to know
about a `Buffered` body:

- The body is read before the hook's timeout starts, so a slow client does not use up the hook's time.
- HTTP/2 and HTTP/3 bodies up to 1 MiB are already in memory when routing starts and are handed over without a
  second read.
- With the endpoint's `Compression.DecompressRequests` and a `Content-Encoding` Switchboard decodes, `Body` holds
  the decoded bytes. Without it, `Body` holds the bytes as sent and `Headers` shows the `Content-Encoding`.
- `Body` shares memory with what is sent to the origin. Read it; do not change it. Use `ReplaceBody` instead.
- A replaced body goes to the origin with a new `Content-Length`, on every retry. A decoded body's replacement is
  sent without the client's `Content-Encoding`. When the body was not decoded, the client's `Content-Encoding` is
  kept, so remove it with `RemoveHeader("Content-Encoding")` when the replacement is plain bytes.
- `ReplaceBody` on any other `BodyState` fails the request with `500`.
- A buffered request is retried under the endpoint's retry rules, even a body over 1 MiB, which would otherwise
  stream and never be retried.
- History records the body as received, not the replacement, when the endpoint captures request bodies;
  `CaptureBodies = false` keeps it out. `Body` is never logged.

Chunked uploads (7.2.0): with `Hooks.DecisionBodyBufferUnknownLength = true`, a body sent without
`Content-Length` is read as it arrives, up to the limit. One that ends within it is `Buffered` and goes to the
origin from memory with a `Content-Length`. One that runs past it is `TooLarge`, and goes to the origin chunked,
the bytes already read first, so the origin gets exactly what the client sent. Code that checks for `Buffered`
works the same for both kinds of body. A client that goes away during the read ends the request as `499` and the
hook does not run.

## Request body filters

A decision sees at most a buffered body. Some checks need the whole body and cannot wait for it in memory: a
signature over every chunk of an upload, a virus scan, a byte or rate limit of your own, a checksum the client
declared. Others change the body as it goes: a format conversion, encryption, redaction. Since 7.3.0 a decision
can put a **request body filter** between the client and the origin. The filter is a `Stream` that wraps the
client's body; Switchboard reads the origin's body from it, so the filter sees every byte before the origin does,
can hold bytes back, and can refuse the body part way through. A refusal aborts the upstream request, so the origin
never receives the end of the body, and the client gets the filter's response.

### Asking for a filter

Two settings and one decision field are needed, so a filter never runs by accident:

- The endpoint sets `Hooks.RequestBodyFilter = true` (it needs a `Hooks.DecisionHandler`), and can name the routes
  with `Hooks.RequestBodyFilterRoutes` in the endpoint route syntax (empty covers every route). The sample turns it
  on for `PUT /v1/projects/{project}/blobs/{name}` only, as its [configuration](#applying-a-configuration) shows.
- The application registers the filter in `Callbacks.RequestBodyFilters` under the endpoint's key, or assigns the
  single `Callbacks.FilterRequestBody`. They resolve like the other keyed delegates.
- The decision sets `RequestBodyFilterMode` to `Inspect` or `Transform`. `None` (the default) runs no filter, so an
  endpoint that allows filters costs nothing on requests whose decision asks for none.

The sample's upload route checks the digest header, rewrites the path, and asks for the filter:

<!-- example: decision-body-filter -->
```csharp
private static GatewayDecision DecideBlobUpload(GatewayDecisionContext ctx, Tenant tenant)
{
    string? internalName = tenant.ToInternal(ctx.RouteParameters["project"]);
    if (internalName == null) return Refuse(tenant, 404, "no such project");
    string? digest = ctx.Headers?[BlobDigestFilter.DigestHeader];
    if (digest == null || digest.Length != 64 || !IsHex(digest))
        return Refuse(tenant, 400, "send X-Content-SHA256 with the body's SHA-256 in hexadecimal");

    GatewayDecision decision = ContinueFor(tenant);
    decision.RewritePath = "/projects/" + internalName + "/blobs/" + ctx.RouteParameters["name"];
    decision.RequestBodyFilterMode = GatewayRequestBodyFilterModeEnum.Inspect;   // BlobDigestFilter checks the body as it streams
    decision.CaptureBodies = false;
    return decision;
}
```

The decision's `State` reaches the filter as `GatewayRequestBodyContext.State`, which is how a hook hands a filter
what it worked out (a verified signing key, a tenant, an expected digest). A decision that asks for a filter fails
closed with `500` (`invalid_decision`) before any origin is contacted when the endpoint does not set
`Hooks.RequestBodyFilter`, the route is outside `Hooks.RequestBodyFilterRoutes`, no delegate is registered, the
request is a WebSocket upgrade or gRPC, or the decision also calls `ReplaceBody`. A request without a body never
calls the filter. A filter forces the request past the response cache unless the decision sets `CacheVaryKey`, as
`ReplaceBody` does.

### Writing a filter

The delegate gets a `GatewayRequestBodyContext` and the client's body as a read-only, forward-only stream, and
returns the stream to read from. Deriving from `GatewayRequestBodyFilterStream` leaves one method to write,
`ReadAsync(Memory<byte>, CancellationToken)`; the base class keeps the inner stream as `Inner`, routes every other
read to that method, and disposes `Inner`. The sample's filter hashes the body and holds the last 16 KiB until the
hash is known:

<!-- example: body-filter-create, body-filter-read -->
```csharp
/// <summary>
/// The filter delegate: wrap the client's body for one request.
/// </summary>
/// <param name="ctx">The request.</param>
/// <param name="inner">The client's body.</param>
/// <returns>The filtered body.</returns>
public static Stream Create(GatewayRequestBodyContext ctx, Stream inner)
{
    // The decision hook already checked the header; the filter's buffer counts against the hook buffer budget.
    string expected = ctx.Headers[DigestHeader]!.ToLowerInvariant();
    IDisposable? lease = ctx.TryReserveBuffer(BufferBytes);
    if (lease == null) throw new GatewayRequestBodyRejectedException(503, "application/json", "{\"error\":\"busy, retry\"}");
    return new BlobDigestFilter(inner, expected, lease);
}

/// <inheritdoc />
public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
{
    while (true)
    {
        if (_Verified) return Release(buffer);

        // Hand on everything but the last HoldBackBytes seen so far.
        if (_Count > HoldBackBytes) return Shift(buffer, _Count - HoldBackBytes);

        int n = await Inner.ReadAsync(_Buffer.AsMemory(_Count), cancellationToken).ConfigureAwait(false);
        if (n == 0)
        {
            string actual = Convert.ToHexString(_Hash.GetHashAndReset()).ToLowerInvariant();
            if (actual != _Expected)
                throw new GatewayRequestBodyRejectedException(400, "application/json", "{\"error\":\"the body does not match X-Content-SHA256\"}");
            _Verified = true;   // the held tail may go now
            continue;
        }

        _Hash.AppendData(_Buffer, _Count, n);
        _Count += n;
    }
}
```

`GatewayRequestBodyContext` carries `RequestId`, `TraceId`, `ListenerId`, `EndpointId`, `HandlerKey`, `Method`,
`Path` (as received, before rewrites), a copy of the request `Headers`, `ClientIp`, `HttpVersion`, the decision's
`State`, the `Mode`, `ContentLength` (the declared length, `-1` when unknown or when the body is decoded), and
`IsBuffered` (true when the whole body was already in memory). `TryReserveBuffer(bytes)` reserves space in the
hook buffer budget for bytes the filter holds; it returns `null` when the budget is full, and every reservation is
released when the filter is done. A filter can choose what a full budget means: the sample refuses with `503`.

Rules for the stream:

- Read the given stream only, and return `0` once, at the end. A read waits for the client under the endpoint's
  idle timeout; there is no other time limit on a streamed body, so do not block on anything else for long.
- To hold bytes back, do not return them yet. To refuse the body, throw
  `GatewayRequestBodyRejectedException(status, contentType, body, headers)` from a read, or from the delegate before
  it returns a stream (as the sample does when `TryReserveBuffer` returns `null`). Either way the client gets that
  response and the upstream request is not started (a body in memory) or is aborted (a streamed body); 7.3.0 answered
  a rejection thrown from the delegate with `500`, so use 7.3.1 or later. The status is 400 to 599; the headers follow
  the decision's rules (no `Content-Type`, framing, or hop-by-hop headers).
- Any other exception is a filter failure: the upstream request is aborted and the client gets `500`. The message
  is never logged or sent; the log has the exception's type only.
- An exception from the given stream (the client went away, the idle timeout, `MaxRequestBodySize`, a body that
  cannot be decoded) is handled exactly as without a filter, even when the filter catches and wraps it.
- Switchboard disposes the returned stream when the body is done, on every outcome.

| `RequestBodyFilterMode` | The filter may | The origin gets |
|---|---|---|
| `Inspect` | Read, hold back, and reject. It must hand on exactly the bytes it read, in order | The client's framing: its `Content-Length`, or chunked. Handing on more bytes than were read so far, or a different total, fails the request with `500` (`invalid_length`) |
| `Transform` | Also change, add, or drop bytes | A streamed body chunked, without `Content-Length`; a body in memory with the output's length. The output is limited by `MaxRequestBodySize` (`413`) |

`MaxRequestBodySize` always counts the client's bytes, after request decompression; the filter sees the decoded
body when the endpoint decompresses requests.

### Where the filter runs

A body that is already in memory (one the decision hook buffered, or a body of up to 1 MiB with a declared length)
is filtered as soon as the decision is accepted, before the response cache and before any origin
is contacted, under `Callbacks.HookTimeoutMs` (`504` when it takes longer). A refusal there means the origin never
sees the request at all. The output is held in memory, counted against the hook buffer budget (`503` with
`Retry-After` when it does not fit), and sent on every retry under the endpoint's retry rules.

Any other body is filtered while it streams to the origin. Such a request is not retried after its body started,
as without a filter; a refused body is never retried or sent to another origin, and does not count against the
origin's health.

### Rejecting mid-stream: what the client sees

When the filter refuses a streamed body, Switchboard aborts the upstream request (an HTTP/1.1 origin connection is
closed before the end of the body; an HTTP/2 origin stream is reset), then answers the client with the filter's
status, content type, body, and headers, decorated like any hook answer (`x-sb-request-id`, CORS). How the
response reaches a client that is still sending depends on the protocol. This was measured with the 7.3.0
integration suite (`V73Int_RequestBodyFilter`):

- HTTP/2 and HTTP/3: the response is sent, then only the request's stream is reset with `NO_ERROR` (RFC 9113,
  section 8.1). The client reads the response and stops sending; the connection stays open for other requests.
- HTTP/1.1: the web server cannot keep a connection whose request body was not read to its end, so it answers with
  `Connection: close` and closes the connection after the response. Closing a socket with unread data resets it,
  and a client that writes its whole body before it reads (the .NET `HttpClient` does) would see the reset instead
  of the response. Switchboard therefore reads and discards the rest of the body, up to 64 MiB or 5 seconds, before
  it answers. Within those bounds every client got the response in the tests (20 of 20 clients that read while
  writing, 10 of 10 that wrote first, `Content-Length` and chunked). A larger remainder gets the response and a
  closed connection, which a client that writes first may see as a reset.

The origin may also answer before the body ends (some origins send `413` early). If the client's response has not
started when the filter refuses, the filter's response wins; otherwise the client connection is closed. If the
origin's response is complete before the filter refuses, the origin's response is relayed.

### Filter failures

| Failure | Client gets | Metrics |
|---|---|---|
| The filter rejects | The rejection's status, body, and headers | outcome `reject`; rejection policy `request_body_rejected` |
| A rejection with an invalid status or headers | `500` | outcome `error`, reason `invalid_response` |
| Any other exception, or a null stream | `500` | outcome `error`, reason `exception` |
| `Inspect` output of the wrong length | `500` | outcome `error`, reason `invalid_length` |
| A body in memory not filtered within `HookTimeoutMs` | `504` | outcome `error`, reason `timeout` |
| `Transform` output over `MaxRequestBodySize` | `413` | outcome `cancelled` |
| The output of a body in memory over the hook buffer budget | `503` with `Retry-After: 1` | outcome `cancelled`; buffer rejection kind `request_filter` |
| The client goes away, or its body fails | As without a filter (`499` in history) | outcome `cancelled` |
| The response already started | The client connection is closed | as above |

Every failure aborts the upstream request; none is retried. The completion summary has `ErrorCategory`
`request_body_rejected` for a rejection, and `RequestBodyBytesForwarded`, the bytes the filter handed to the origin
(`0` when a body in memory was refused before any origin was contacted, `null` when no filter ran).

## Response transforms

A gateway that renames things on the way in usually has to rename them back on the way out: in JSON lists, XML
documents, error bodies, `Location` headers, and streams of server-sent events. A decision can ask to see the
origin's response and change it before the client gets it.

### Asking for a transform

The decision hook chooses per request, on a `Continue` decision:

| Member | Default | Meaning |
|---|---|---|
| `ResponseMode` | `None` | `None` runs no transform. `HeadersOnly`, `Buffered`, `EventStream`, `Stream`, and `ByContentType` are described below |
| `ResponseBufferLimitBytes` | 1 MiB | Largest body (`Buffered`) or single event or line (`EventStream`, `Stream`) held in memory, from 1 KiB to 256 MiB (64 MiB before 7.2.0); clamped |
| `OnUnbufferableResponse` | `PassThrough` | What happens to a response `Buffered` cannot hold, or a stream that cannot be parsed: `PassThrough` relays it untouched with `HeadersOnly` semantics; `Fail502` answers `502` `BadGateway`; `Stream` (7.2.0) sends it through the event or chunk transform instead |
| `ResponseModeRules` | `null` | Rules for `ByContentType`, first match wins; `null` uses the endpoint's `Hooks.ResponseModeRules`, or the defaults (7.2.0) |
| `StreamItemLimitBytes` | `null` | Largest single event or line, and largest item a transform may emit, from 1 KiB to 256 MiB; `null` uses `ResponseBufferLimitBytes` (7.2.0) |
| `ChunkFraming` | `Raw` | How `Stream` cuts the body: `Raw` (each read, up to 16 KiB) or `Lines` (one line, LF included) (7.2.0) |
| `NotifyStreamEnd` | `false` | Call the event or chunk transform once more when the body ends, so it can add trailing data (7.2.0) |
| `BufferUnknownLength` | `false` | Read a `Buffered` body without `Content-Length` into memory when it ends within the limit (7.2.0) |

The matching delegate must be registered: an entry under the endpoint's key in `ResponseTransforms`, or else
`TransformResponse`, for `HeadersOnly` and `Buffered`; an entry in `EventTransforms`, or else `TransformEvent`, for
`EventStream`; an entry in `ChunkTransforms`, or else `TransformChunk`, for `Stream`. For `ByContentType`, every
mode a rule names needs its delegate. They are read once, when the decision is accepted, and a decision whose
delegate is missing is answered `500` (hook error reason `invalid_decision`). The decision's `State` reaches every transform
of the request. A transform gets `Callbacks.HookTimeoutMs` per response or per event; `Hooks.DecisionTimeoutMs`
applies to the decision hook only.
The sample asks for `Buffered` with `Fail502` on its JSON routes, because a body it could not rename must never
reach a tenant.

### Choosing the mode by content type

Some routes answer JSON on one request and a stream on the next: a model API that streams only when asked, or a
feed that switches to server-sent events for a long poll. With `ResponseMode = ByContentType` the mode is chosen
when the origin's headers arrive, by the first rule whose content type matches the origin's `Content-Type`:

| Rule `ContentType` | Matches |
|---|---|
| `application/json` | That media type exactly; parameters such as `charset` and letter case are ignored |
| `text/*` | Any subtype of the type |
| `*/*` | Every response, including one without `Content-Type` (which matches nothing else) |

A rule's `Mode` is `HeadersOnly`, `Buffered`, `EventStream`, or `Stream`. The rules come from the decision's
`ResponseModeRules`; when it has none, from the endpoint's `Hooks.ResponseModeRules` (editable in the dashboard's
endpoint policy editor, Hooks section); when that is empty too, from `GatewayResponseModeRule.Defaults()`:
`text/event-stream` to `EventStream`, `application/x-ndjson` to `Stream`, and `*/*` to `Buffered`. At most 32
rules; a rule naming `None` or `ByContentType`, a content type with parameters, or a malformed one makes the
decision invalid (`500`), and the configuration validator reports the endpoint's rules as `InvalidResponseModeRule`.
A response no rule matches, and a response without a body, gets `HeadersOnly` semantics. The transform sees what
the decision asked for in `RequestedMode` (`ByContentType`) and what it got in `Mode`.

The sample's feed route answers newline-delimited JSON or, with `?format=json`, one JSON document:

<!-- example: decision-by-content-type -->
```csharp
private static void ChooseByContentType(GatewayDecision decision)
{
    // The feed answers JSON or newline-delimited JSON; the origin's Content-Type picks the transform.
    decision.ResponseMode = GatewayResponseModeEnum.ByContentType;
    decision.ResponseModeRules = new List<GatewayResponseModeRule>
    {
        new GatewayResponseModeRule("application/x-ndjson", GatewayResponseModeEnum.Stream),
        new GatewayResponseModeRule("application/json", GatewayResponseModeEnum.Buffered),
        new GatewayResponseModeRule("text/event-stream", GatewayResponseModeEnum.EventStream)
    };
    decision.ChunkFraming = GatewayChunkFramingEnum.Lines;                // one NDJSON record per chunk transform call
    decision.StreamItemLimitBytes = 64 * 1024;                            // a longer record fails the stream
    decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;   // a JSON body too large to buffer is refused
}
```

Every resolution is counted in `switchboard_response_mode_resolved_total` with the requested and resolved mode
(`resolved` is `Unbufferable` when the response was refused with `502`).

### Transforming a response

`TransformResponse` receives a `GatewayResponseContext`, changes it in place, and returns.

| Member | Meaning |
|---|---|
| `RequestId`, `TraceId`, `ListenerId`, `EndpointId`, `HandlerKey`, `OriginId`, `Method`, `Path` | The request, the endpoint, and the origin that answered |
| `State` | The decision's `State` |
| `RequestedMode`, `Mode` | What the decision asked for, and what the transform got: `HeadersOnly` or `Buffered` |
| `OriginStatusCode`, `OriginContentLength` | The origin's status and declared length, for reference |
| `StatusCode` | Status sent to the client. Only `Buffered` may change it (200 to 599) |
| `ContentType` | `Content-Type` sent to the client |
| `Headers` | The origin's response headers, hop-by-hop headers already removed. Change them in place |
| `Body`, `GetBodyText()`, `ReplaceBody(body, contentType)`, `ReplaceBodyText(text, contentType)` | The body, in `Buffered` mode only; `null` in `HeadersOnly` |

The sample maps every internal project name in a JSON body back to the tenant's public name:

<!-- example: transform-response -->
```csharp
public static Task TransformResponseAsync(GatewayResponseContext ctx, CancellationToken token)
{
    if (ctx.State is not Tenant tenant || ctx.Mode != GatewayResponseModeEnum.Buffered) return Task.CompletedTask;
    if (ctx.ContentType == null || !ctx.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;

    JsonNode? body = JsonNames.TryParse(ctx.GetBodyText());
    if (body != null && JsonNames.RenameValues(body, tenant.ToPublic) > 0)
    {
        ctx.ReplaceBodyText(body.ToJsonString());
        ctx.Headers.Remove("ETag");   // the origin's ETag described the old body
    }
    return Task.CompletedTask;
}
```

The rules:

- `HeadersOnly` changes headers only, and the body streams as it would without a transform. Changing
  `StatusCode` or `Body` in this mode is invalid.
- `Buffered` applies to a response with a `Content-Length` up to `ResponseBufferLimitBytes`, which is read into
  memory first (above 1 MiB too, up to the limit). `Content-Length` is computed from the body the transform
  leaves, so a longer or shorter body needs no header changes. A response without a length, over the limit, or in
  an encoding Switchboard cannot decode follows `OnUnbufferableResponse`; under `PassThrough` the transform still
  runs, with `Mode` `HeadersOnly`.
- A response without a body (`HEAD`, `204`, `304`) is `HeadersOnly` whatever the decision asked for (`Mode` is
  `HeadersOnly`, `RequestedMode` is what the decision asked for). With a `Buffered` or `EventStream` transform, a
  `HEAD` response keeps the origin's `Content-Length`, the length of the untransformed body. Use `GET` when the
  transformed length matters.
- `Headers` cannot be left holding `Content-Length`, `Transfer-Encoding`, `Connection` or another hop-by-hop
  header, or `Content-Type` (use `ContentType`), and values cannot contain CR, LF, or NUL. A response that fails
  these checks is answered `500`.
- When the body changes, an origin `ETag`, `Content-MD5`, or `Digest` no longer matches it. Remove or replace them,
  as the sample does with `ETag`.

### Transforming server-sent events

With `ResponseMode = EventStream` and a `text/event-stream` response, `TransformEvent` is called once per complete
event, in order, while the stream is relayed. Events are parsed across reads, so an event split over any number of
network reads arrives whole, and CR LF, LF, and CR line endings are all recognized. `TransformResponse`, if
assigned, first sees the head of the response as in `HeadersOnly`. A response that is not an event stream gets
`HeadersOnly` semantics.

`GatewayEventStreamContext` carries the request members above, `State`, the response's `StatusCode` and
`ContentType`, a `Sequence` number from 0, and `Event`, a `GatewayServerSentEvent`:

| Member | Meaning |
|---|---|
| `Fields` | Every line of the event in order, as `GatewayServerSentEventField` (`Name`, `Value`, `IsComment`) |
| `Data` | The `data` lines joined with `\n`. Setting it replaces them, one line per line of the value; `null` removes them |
| `EventType`, `Id`, `Retry` | The `event`, `id`, and `retry` lines; setting `null` removes them |
| `Comments`, `AddComment(text)` | Comment lines (`: text`) |
| `LineEnding` | The event's line ending, used for lines the transform changes or adds |
| `GatewayServerSentEvent.Create(data, eventType, id)` | A new event, for a transform that builds its own |

`ctx.Drop()` removes the event from the stream; `Forward()` undoes it. The sample drops the origin's `ping` events
and renames the project in the JSON data of the rest:

<!-- example: transform-event -->
```csharp
public static Task TransformEventAsync(GatewayEventStreamContext ctx, CancellationToken token)
{
    if (ctx.Event.EventType == "ping")
    {
        ctx.Drop();
        return Task.CompletedTask;
    }

    if (ctx.State is Tenant tenant)
    {
        JsonNode? data = JsonNames.TryParse(ctx.Event.Data);
        if (data != null && JsonNames.RenameValues(data, tenant.ToPublic) > 0) ctx.Event.Data = data.ToJsonString();
    }
    return Task.CompletedTask;
}
```

An event the transform leaves unchanged is sent byte for byte. In a changed event, unchanged lines keep their
bytes and changed lines are written as `name: value`. Blank lines between events and a leading byte order mark
pass through untouched. An unfinished event at the end of the stream is dropped, as a browser would drop it. An
event larger than `StreamItemLimitBytes` (or `ResponseBufferLimitBytes` when that is not set) fails the stream.
Field names cannot contain `:` or line breaks and values cannot contain line breaks; an invalid event fails the
stream.

A transform can add events around the one it was given: `ctx.EmitBefore(evt)` and `ctx.EmitAfter(evt)` queue events
sent before and after it, in call order, whether the event itself is forwarded, changed, or dropped. Emitted events
are checked like changed ones, and one larger than the item limit fails the stream. With `NotifyStreamEnd = true`,
the transform is called once more when the origin's body ends normally, with `IsEndOfStream` true and an empty
`Event`; events it emits then (`EmitBefore` first, then `EmitAfter`) are the last of the stream, for a summary or a
`[DONE]` marker. That call is not made when the client left, the origin failed, or the stream failed.
`Drop()` is ignored at the end of the stream.

### Transforming a streamed body

With `ResponseMode = Stream`, the body is relayed as it arrives, and `TransformChunk` (or the `ChunkTransforms`
entry for the endpoint's key) sees it piece by piece. `ChunkFraming = Raw` hands over each read from the origin, up
to 16 KiB; the boundaries carry no meaning and differ between requests. `ChunkFraming = Lines` hands over one line
at a time, LF (and a CR before it) included, carried across reads; a last line without LF is handed over when the
body ends, and a line longer than the item limit fails the stream. `TransformResponse`, if assigned, first sees the
head as in `HeadersOnly`. The response goes out chunked, without `Content-Length`.

`GatewayResponseChunkContext` carries the request members, `State`, `StatusCode`, `ContentType`, a `Sequence` number
from 0, and `Data`, valid only during the call (copy it to keep it). The transform leaves the chunk as it is
(`Forward()`, the default), replaces it (`Replace(bytes)`), drops it (`Drop()`), and may add bytes before and after
it (`EmitBefore`, `EmitAfter`); `NotifyStreamEnd` and `IsEndOfStream` work as for events. The sample renames the
project in each NDJSON record:

<!-- example: transform-chunk -->
```csharp
public static Task TransformChunkAsync(GatewayResponseChunkContext ctx, CancellationToken token)
{
    if (ctx.IsEndOfStream || ctx.State is not Tenant tenant) return Task.CompletedTask;

    JsonNode? record = JsonNames.TryParse(Encoding.UTF8.GetString(ctx.Data.Span));
    if (record != null && JsonNames.RenameValues(record, tenant.ToPublic) > 0)
        ctx.Replace(Encoding.UTF8.GetBytes(record.ToJsonString() + "\n"));
    return Task.CompletedTask;
}
```

The relay is strictly serial: one read from the origin, one transform call, one write to the client, then the
next read. There is no queue in between, so a client that reads slowly slows the origin down by the usual TCP
flow control, and memory per stream stays at one read buffer plus one pending line. Every chunk is counted in
`switchboard_hook_invocations_total` with hook `chunk` and outcome `forward`, `drop`, or `transform`.

`BufferUnknownLength = true` lets `Buffered` read a body without `Content-Length` (chunked, or ended by closing the
connection) when it ends within `ResponseBufferLimitBytes`. A longer body follows `OnUnbufferableResponse`: the
bytes already read are sent first, byte for byte, then the rest as it arrives, untouched under `PassThrough` or
through the chunk transform under `Stream`. An event stream is never read this way.

### What is never transformed

- A response that is retried. A response deferred for a [retry](POLICIES.md#retrypolicy) is discarded; the
  transform runs once, on the response that is sent, and `OriginId` names the origin that sent it.
- gRPC calls, which ignore `ResponseMode`, and WebSocket upgrades (use an [interceptor](#websocket-interception)).
- `Respond` answers, cache hits, and responses Switchboard generates itself (errors, rejections).
- Answers from an endpoint `Action` of `Respond` or `Redirect`, and from a `ResponseRules` entry that responds, redirects,
  or uses a template: the rule replaces the origin response before the transform. The response of a `Forward` rule is
  transformed.
- Background stale-while-revalidate refreshes, which only store an origin response in the cache.
- A body compressed in a coding Switchboard cannot decode, for `Buffered`, `EventStream`, and `Stream`: it follows
  `OnUnbufferableResponse`, and `Stream` there answers `502`, because a compressed stream cannot be cut into events
  or lines.
- Under `ByContentType`, a response no rule matches: the response transform sees its head only (`HeadersOnly`).

### Transform failures

Transforms fail closed, so a broken transform never sends the origin's untransformed response.

| What happened | Response | `switchboard_hook_errors_total` reason |
|---|---|---|
| A transform threw, before any byte was sent | `500` `InternalError` | `exception` |
| The response or event failed validation, before any byte was sent | `500` `InternalError` | `invalid_response` |
| A transform ran past `HookTimeoutMs`, before any byte was sent | `504` `GatewayTimeout` | `timeout` |
| An event (read or emitted) was over the item limit, before any byte was sent | `502` `BadGateway` | `event_too_large` |
| A line or emitted chunk in `Stream` mode was over the item limit, before any byte was sent | `502` `BadGateway` | `item_too_large` |
| Any of these after an event stream or a streamed body started | The client connection is closed | as above |
| The client went away | Nothing reaches the client | `cancelled` |
| `Fail502` and a response that cannot be buffered, or `Stream` fallback without the needed delegate or for a compressed body | `502` `BadGateway` | none; outcome `unbufferable` |

A stream closed early ends without the final chunk, so the client sees an error, never a clean end. Closing an
event stream that has started is supported on HTTP/1.1; over HTTP/2 and HTTP/3 the stream ends at the last
complete event. Hook errors in `Stream` mode are recorded with hook `chunk`. The log line names the request ID and the exception type, never the body, headers, event, or
state. The origin is not counted as failed for passive health checks, because it answered. A stream closed after
it started is recorded with the origin's status and an error message in request history.

## Caching and compression

The cache key is the URL the client sent, and a hook can make two callers with the same URL get different
answers. Two rules keep one caller's response away from another:

- A request whose decision sets any `ResponseMode` other than `None` bypasses the cache for both lookup and store
  (`X-Cache: BYPASS`). A response transformed for one tenant is never stored and served to another, and a cached
  response never skips a transform.
- A `Continue` decision that rewrites the request (`RewritePath`, `RewriteQuery`, `SetHeaders`, `RemoveHeaders`,
  `ReplaceBody`, or `RequestBodyFilterMode`) bypasses the cache the same way, with no lookup, no store, and no stale-while-revalidate
  refresh, unless it sets `CacheVaryKey`.

`CacheVaryKey` opts a rewritten request back in. Set it to the value the rewrite depends on, such as
`"tenant:" + tenant.Id` next to a `RewritePath` built from the tenant's project. The request is then looked up and
stored under its URL plus that key, so it shares entries only with requests whose decision gave the same key. The
key is written into the cache store's keys, so keep tokens and personal data out of it. Purging the URL removes
every partition, and a decision with a transform still bypasses the cache whatever the key says.

A decision that changes only `Identity`, `Claims`, `State`, history tags, or `CaptureBodies` is cached as before,
and a `Respond` answer is never cached. The sample has no cache policy on its endpoint, so none of this changes
what it does; its `Continue` decisions all rewrite (they remove `Authorization` and set `X-Tenant-Id`), so they
would bypass a cache added to that endpoint until they set `CacheVaryKey` to the tenant.
[CACHING.md, Decision hooks that rewrite requests](CACHING.md#decision-hooks-that-rewrite-requests) has the cache
side of the rules.

Compression works around the transforms in both directions:

- On the way in, `Compression.DecompressRequests` decodes a buffered body before the decision hook sees it (see
  [Request bodies](#request-bodies)).
- On the way to the origin, a `Buffered`, `EventStream`, `Stream`, or `ByContentType` decision sends `Accept-Encoding: identity`, so the
  transform gets plain bytes. An origin that compresses a `Buffered` body anyway with gzip, deflate, or br has it
  decoded first (and `Content-Encoding` removed); another coding, or a compressed event stream, cannot be read and
  follows `OnUnbufferableResponse`. `HeadersOnly` leaves the client's `Accept-Encoding` alone.
- On the way out, the endpoint's `Compression` policy applies to the transformed body and to `Respond` answers,
  when the client accepts it. Event streams are relayed as they are read and never compressed.
- WebSocket upgrades through an interceptor are sent to the origin without `Sec-WebSocket-Extensions`, so
  `permessage-deflate` is never negotiated and the interceptor sees plain payloads.

## WebSocket interception

Without an interceptor, Switchboard relays a WebSocket connection as bytes after the `101`. An endpoint can
instead hand each message to the application, which can then authorize every call on a JSON-RPC, GraphQL, or chat
socket, rewrite fields both ways, and drop events the caller may not see.

### Registering an interceptor

Register an `IWebSocketInterceptorFactory` under a key in `Callbacks.WebSocketInterceptors` and name the key in
the endpoint's `Hooks.WebSocketInterceptor`, as the sample's [callbacks](#callbacks-and-handler-keys) and
[configuration](#applying-a-configuration) do. `Hooks.WebSocketMaxMessageBytes` (default 1 MiB, 1 KiB to 256 MiB since 7.2.0, 64 MiB before)
caps a message after reassembly; a larger one closes the connection with `1009`. A message the hook buffer budget
cannot hold closes it with `1013` ("Try again later") instead; see [Performance](#performance).

The upgrade request runs the whole pipeline first, including the decision hook, which is where the sample
authenticates the tenant and rewrites the path. Once the origin has answered `101`, the factory's `Create` is
called once for the connection with a `WebSocketInterceptorContext`:

| Member | Meaning |
|---|---|
| `RequestId` | The upgrade's `x-sb-request-id`, which is also the connection ID |
| `ListenerId`, `EndpointId`, `OriginId` | Where the connection arrived, what it matched, and where it is relayed |
| `HandlerKey` | The endpoint's `WebSocketInterceptor` key, so one factory can serve several endpoints |
| `Path`, `Headers` | The upgrade request as received (a copy) |
| `SubProtocol` | The subprotocol the origin chose, or null; it passes through |
| `ClientIp`, `Identity` | The resolved client address and the identity from authentication or the decision hook |
| `State` | The decision hook's `State` for the upgrade, unchanged |
| `MaxMessageBytes` | The endpoint's `WebSocketMaxMessageBytes` |
| `Connection` | An `IWebSocketConnectionHandle` for closing the connection later |

The sample's factory takes the tenant from `State`:

<!-- example: interceptor-factory -->
```csharp
public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
{
    Tenant tenant = context.State as Tenant
        ?? throw new InvalidOperationException("The upgrade reached the interceptor without a tenant.");
    return new ProjectSocketInterceptor(tenant);
}
```

### Messages and verdicts

An interceptor implements `OnClientMessageAsync` and `OnOriginMessageAsync`. A `WebSocketMessage` is one complete
text or binary message, with fragments reassembled. It carries `Direction`, `MessageType`, `Payload`, and
`GetText()`. The payload lives in a pooled buffer that Switchboard reuses once the verdict is in, so copy it to
keep it. Ping, pong, and close frames are answered by Switchboard and never reach the interceptor.

| Verdict | Effect |
|---|---|
| `WebSocketVerdict.Forward()` | Send the message on unchanged |
| `WebSocketVerdict.Forward(payload, type)` or `Forward(text)` | Send this payload on instead |
| `WebSocketVerdict.Drop()` | Discard the message |
| `WebSocketVerdict.Reply(payload, type)` or `Reply(text)` | Discard the message and send this payload back to the side it came from |
| `WebSocketVerdict.Close(code, reason)` | Close both sides with this code (1000 to 1003, 1007 to 1011, or 3000 to 4999) and reason (at most 123 UTF-8 bytes) |

The factory methods check their arguments: a text payload must be valid UTF-8, and a reserved close code throws
`ArgumentOutOfRangeException`. The sample's clients send `{"project":"images", ...}` while the origin speaks
`{"projectId":"p-7f3a91", ...}`, so the interceptor renames the field and maps its value both ways. A message
about a project the tenant does not have is answered by the interceptor and never reaches the origin:

<!-- example: interceptor-client, interceptor-origin -->
```csharp
public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
{
    if (message.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Drop());

    JsonObject? obj = JsonNames.TryParse(message.GetText()) as JsonObject;
    if (obj == null || !JsonNames.RenameProperty(obj, "project", "projectId", _Tenant.ToInternal))
        return Task.FromResult(WebSocketVerdict.Reply("{\"error\":\"unknown project\"}"));   // answered here; the origin never sees it

    return Task.FromResult(WebSocketVerdict.Forward(obj.ToJsonString()));
}

public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
{
    if (message.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Forward());

    JsonObject? obj = JsonNames.TryParse(message.GetText()) as JsonObject;
    if (obj == null || !JsonNames.RenameProperty(obj, "projectId", "project", _Tenant.ToPublic))
        return Task.FromResult(WebSocketVerdict.Drop());   // never pass on a message that names an internal project

    return Task.FromResult(WebSocketVerdict.Forward(obj.ToJsonString()));
}
```

Messages of one direction reach the interceptor one at a time and in order, and the next one waits for the
verdict. The two directions run at the same time, so the two methods can run concurrently on one interceptor.
Each call gets `Callbacks.HookTimeoutMs`. An interceptor that implements `IDisposable` or `IAsyncDisposable` is
disposed when the connection ends.

### Closing a connection from the application

`SwitchboardDaemon.GetWebSocketConnections(endpointIdentifier)` lists the open intercepted connections of one
endpoint, oldest first, or of every endpoint when the identifier is null. Each `IWebSocketConnectionHandle` has
`ConnectionId`, `EndpointId`, `ListenerId`, `OriginId`, `Identity`, `State`, `OpenedUtc`, and `IsOpen`.
`CloseAsync(code, reason)` sends both sides a close frame and returns once the connection has ended (a side that
does not finish its close handshake is aborted after 5 seconds). The sample's admin route closes every socket of
one tenant, without holding the admin request for a slow client:

<!-- example: websocket-close -->
```csharp
private static async Task<int> DisconnectAsync(SwitchboardDaemon daemon, string tenantId, CancellationToken token)
{
    List<Task> closing = new List<Task>();
    foreach (IWebSocketConnectionHandle connection in daemon.GetWebSocketConnections(SampleGatewayHost.ApiEndpointId))
    {
        if (connection.Identity == tenantId) closing.Add(connection.CloseAsync(4001, "disconnected by the administrator", token));
    }

    try
    {
        // CloseAsync returns once both close handshakes finished; do not hold the admin request for a slow client.
        await Task.WhenAll(closing).WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
    }
    catch (TimeoutException)
    {
        // The close frames are sent; Switchboard aborts a side that does not answer within 5 seconds.
    }
    return closing.Count;
}
```

Connections on endpoints without an interceptor are relayed as bytes and are not listed. At shutdown, intercepted
connections are closed with `1001` as soon as the listeners stop accepting, so their clients reconnect to another
instance instead of holding the drain open. An origin drain does not close them, as it does not close byte-relayed
tunnels.

### WebSocket failures

Interception fails closed, like the decision hook.

| What happened | Result | `switchboard_hook_errors_total` reason |
|---|---|---|
| The endpoint names a key with no registered factory | The upgrade gets `503` `ServiceUnavailable`; the origin is never contacted | `not_registered` |
| The factory threw | Both sides closed with `1011` | `exception` |
| The factory returned null, or the interceptor returned a null verdict | Both sides closed with `1011` | `invalid_verdict` |
| The interceptor threw | Both sides closed with `1011` | `exception` |
| The interceptor ran past `HookTimeoutMs` | Both sides closed with `1011` | `timeout` |
| A message was larger than `WebSocketMaxMessageBytes` | Both sides closed with `1009`; the interceptor never sees it | none |

The log line names the request ID, the endpoint, and the exception type, never the message or the state. The
upgrade's request history record notes a `1011` or `1009` close in its error message. `HookHandlerNotRegistered`
covers interceptor keys too, with `hook` set to `WebSocket`.

## TCP session handlers

By default a TCP endpoint relays bytes: Switchboard picks an origin when a client connects and copies bytes both
ways until one side closes. A TCP session handler takes over each connection of a TCP endpoint instead. It reads
and writes the client itself, decides when to open origin connections and how many, can reconnect when an origin
goes away, and can hand the rest of the session to the relay. Typical uses are answering a protocol's login (a
Redis `AUTH`, a password line) at the gateway, or keeping a long-lived subscription alive across an origin
failure.

Wiring takes three steps, all visible in the sample: implement `ITcpSessionHandlerFactory` and
`ITcpSessionHandler` (namespace `Switchboard.Core.Tcp`), register the factory under a key in
`Callbacks.TcpSessionHandlers`, and set the TCP endpoint's `Handler` to that key. `Handler` null, the default,
keeps the plain relay. The dashboard shows the key read only, with the hint "Set by the embedding application".

When an endpoint's key has no registered factory, each connection is reset at accept and recorded with close
reason `HandlerError` (connections outcome `handler_not_registered`), and the first such connection logs a warning
naming the endpoint and key. The start step, and any later `Callbacks` assignment, logs `HookHandlerNotRegistered`
for the endpoint, and `POST /config/validate` and `ApplyConfigurationAsync` report it with field `Handler` and
hook `TcpSession`.

### The factory and the handler

`ITcpSessionHandlerFactory.Create(TcpSessionContext)` is called once per accepted connection, possibly from many
threads at once, after the inbound PROXY header (when the listener accepts one), the endpoint's IP filter, and the
listener's connection limit. It returns the `ITcpSessionHandler` whose `RunAsync(context, token)` is the session:
the connection lasts as long as `RunAsync`. A handler that also implements `IAsyncDisposable` or `IDisposable` is
disposed after `RunAsync` ends.

`token` is cancelled when the proxy closes the connection: the endpoint's `IdleTimeoutMs` (no byte in either
direction on the client or any origin stream) or `MaxConnectionLifetimeMs`, a drain deadline, or shutdown. Return
promptly when it is cancelled. A handler still running one second later has its sockets reset so its reads and
writes fail, and after five more seconds the session is recorded without waiting for it. At shutdown,
`SwitchboardDaemon.Dispose` waits through that whole window, plus the graceful close, before history and the
completion queue stop, so a handler that ignores its token still gets its session row and `TcpSessionSummary`.
With such a handler, `Dispose` can take about 9 seconds. A factory that throws or returns null, and a handler that
throws, reset the client with close reason `HandlerError`.

`ClientStream` and `TcpOriginConnection.Stream` allow one read and one write at a time. Since 7.2.2 their
`ReadAsync` and `WriteAsync` return `ValueTask`s backed by pooled state, so a read or write that has to wait for
the socket allocates nothing: await each one once, right away, and never store it or await it twice (the
`ValueTask` contract, which misuse would now break silently instead of harmlessly).

### TcpSessionContext

| Member | Description |
|---|---|
| `ConnectionId` | The connection's GUID, the `ConnectionGUID` of its TCP session record |
| `ListenerId`, `EndpointId`, `HandlerKey` | The TCP listener, the TCP endpoint, and the key the factory is registered under |
| `ClientStream` | The client connection. Bytes a `V2Optional` listener read while looking for a PROXY header come first. Reads and writes count as the session's bytes from and to the client |
| `ClientEndPoint` | The client: the address in the load balancer's PROXY header when one was read, else the socket peer |
| `PeerEndPoint` | The socket peer (the load balancer when a PROXY header was read) |
| `LocalEndPoint` | The address the client connected to (the header's destination when one was read) |
| `ProxyProtocolReceived` | True when the listener read a PROXY v2 header from a trusted peer |
| `Sni` | The TLS server name of the client's ClientHello, when `CaptureSni` is on and the handler has read it |
| `DrainToken` | Cancelled when a drain of the endpoint, an origin of this session, or the listener starts, before the connection is closed |
| `DrainDeadlineUtc` | When a started drain will close the connection; null otherwise |
| `ConnectAttempts` | Origins dialed so far, failover included |
| `State` | Free for the handler, for example the authenticated user. Switchboard never reads, logs, or stores it, and hands it to `TcpSessionCompleted` |
| `DialOriginAsync(token)` | Open a connection to an origin of the endpoint |

### Dialing origins and relaying

`DialOriginAsync` picks an origin the way the relay does: the endpoint's `LoadBalancing`, skipping unhealthy,
ejected, draining, and full (`MaxParallelRequests`) origins, `ConnectTimeoutMs` per origin with failover to the
next, and passive ejection on failures. When the endpoint's `ProxyProtocol` is `V2`, the PROXY header (with the
client from `ClientEndPoint`) is sent before the connection is returned. It may be called as many times as the
handler needs, for example to reconnect after an origin stops. Calls on one session may overlap; they run one at a
time, and each returns its own connection. It returns a `TcpOriginConnection` (`Stream`,
`OriginId`, `OriginEndPoint`, `IsClosed`); dispose it to close the origin connection and give back the origin's
connection slot; the session's other connections stay open. Connections still open when the session ends are
closed for the handler. When no origin can be
reached it throws `TcpOriginDialException`, whose `Reason` is the close reason (`ConnectRefused`,
`ConnectTimeout`, `DnsError`, or `NoHealthyOrigin`); a handler that lets it escape ends the session with that
reason. After the session ends, `DialOriginAsync` throws `ObjectDisposedException`.

`TcpRelay.PumpAsync(client, origin, token)` copies both directions until both have ended, with the same code the
plain relay uses: when one side finishes sending (FIN), the other side's sending is shut down and the opposite
direction continues; a reset or error on either side aborts both. It returns `ClientFin` or `OriginFin`, the side
that finished first, after a clean end, and throws `IOException` after a reset (`OperationCanceledException` when
`token` is cancelled). If either stream throws something other than an I/O or socket error, both sides are reset,
both directions are awaited and their buffers returned, and `PumpAsync` rethrows the original exception, with its
type and stack trace. It works on any pair of streams. On `ClientStream` and a `TcpOriginConnection.Stream`, the
session records the relay's end as its close reason.

The sample's handler asks for a password line, `AUTH` and a tenant token, before it dials anything. It reads the
line one byte at a time so that nothing after it is consumed, because those bytes belong to the relay:

<!-- example: tcp-handler -->
```csharp
public async Task RunAsync(TcpSessionContext ctx, CancellationToken token)
{
    await WriteAsync(ctx.ClientStream, "AUTH required\r\n", token).ConfigureAwait(false);

    string? line = await ReadLineAsync(ctx.ClientStream, token).ConfigureAwait(false);
    Tenant? tenant = line != null && line.StartsWith("AUTH ", StringComparison.Ordinal)
        ? TenantDirectory.FindByToken(line.Substring(5).Trim())
        : null;

    if (tenant == null || tenant.Suspended)
    {
        await WriteAsync(ctx.ClientStream, "-ERR invalid token\r\n", token).ConfigureAwait(false);
        return;   // close reason HandlerClosed; no origin was dialed
    }

    ctx.State = tenant;   // reaches Callbacks.TcpSessionCompleted with the session summary
    await WriteAsync(ctx.ClientStream, "+OK\r\n", token).ConfigureAwait(false);

    await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token).ConfigureAwait(false))
    {
        await TcpRelay.PumpAsync(ctx.ClientStream, origin.Stream, token).ConfigureAwait(false);
    }
}
```

The test suite has a fuller example: `src/Test.Shared/Harness/RespAuthHandler.cs` and `RespAuthSession.cs` answer
Redis `AUTH` at the gateway, relay every other command, track `SUBSCRIBE` channels, and on an origin failure dial
the next origin and subscribe again.

### What still applies to a handler session

The listener's `MaxConnections`, inbound PROXY header, and SNI capture all apply, as do the endpoint's
`IpFilter`, idle and lifetime limits, and draining (the connection closes with a FIN at the drain deadline,
`Drained`), TCP session history with its sampling, and the TCP metrics. Watch `DrainToken` to tell the client to
reconnect elsewhere (a protocol's redirect or goodbye message) and return before `DrainDeadlineUtc`; a handler that
returns ends with `HandlerClosed` and a FIN, and one that ignores the drain is closed at the deadline.

In the session history, `BytesFromClient` and `BytesToClient` count what the handler read from and wrote to
`ClientStream`, `OriginIdentifier` is the last origin dialed, and `ConnectAttempts` counts every dial. The close
reason is the relay's end when the handler finished with `PumpAsync`, `HandlerClosed` when it returned on its own
(outcome `Clean`), `HandlerError` when it failed (`ResetOrTimeout`), `ClientRst` or `OriginRst` when a stream it
used was reset, the dial's reason when a dial failure escaped, or the proxy's reason (`IdleTimeout`,
`LifetimeExceeded`, `Drained`, `ShutDown`). Exceptions are logged with their type only; the client stream,
`State`, and anything the handler reads are never logged.

## Completion callbacks

An application that keeps its own usage records, audit trail, or per-tenant history needs to know how each
request ended, including the ones Switchboard refused before an origin saw them. `RequestCompleted` and
`TcpSessionCompleted` give it one summary per HTTP request and one per TCP connection, after the response finished
or the connection closed. The sample counts usage per tenant, taking the tenant from the `State` the decision hook
or the TCP handler set, so nothing is looked up twice:

<!-- example: completion-request, completion-tcp -->
```csharp
public void OnRequestCompleted(GatewayRequestSummary summary)
{
    string key = (summary.State as Tenant)?.Id ?? Anonymous;
    _Usage.GetOrAdd(key, _ => new TenantUsage()).AddRequest(summary.StatusCode, summary.BytesIn, summary.BytesOut);
}

public void OnTcpSessionCompleted(TcpSessionSummary summary)
{
    string key = (summary.State as Tenant)?.Id ?? Anonymous;
    _Usage.GetOrAdd(key, _ => new TenantUsage()).AddTcpSession(summary.BytesFromClient + summary.BytesToClient);
}
```

The callbacks never run on the request path. Each summary goes onto a bounded queue, and one background consumer
calls the callback, one summary at a time, in the order the requests ended. The client has its response before the
callback runs, so a slow callback backs up the queue and leaves requests alone. Leave both callbacks null and
Switchboard builds no summary and creates no queue. The delegate is read when the request ends, so assigning a
new one applies to requests that end afterwards.

### Which requests get a summary

Every request that reaches the gateway's request handling on an HTTP listener gets exactly one:

- requests relayed to an origin, whatever the origin answered, including its own errors;
- requests the decision hook answered with `Respond`, and those it failed closed (500, 503, 504);
- requests a policy refused: the IP filter, maintenance, the HTTP/1.0 block, authentication, the rate limit, the
  origin capacity limit, the body size limit, a request body that cannot be decoded, a pinned origin that is
  unavailable;
- origin timeouts, origins that could not be reached, and requests whose client went away;
- requests that match no endpoint (the 400, or the 404 that names the management port);
- CORS preflights Switchboard answers itself, and `OPTIONS` requests no endpoint serves (answered with `Allow`);
- WebSocket upgrades, once the tunnel has closed, so the summary has the tunnel's duration and bytes.

Not summarized: Switchboard's built-in homepage and favicon when no endpoint serves `/` or `/favicon.ico`, the
health and readiness routes, the management API, and requests the web server rejects before routing (a malformed
request line, for example). A request served from the cache with stale-while-revalidate gets its summary after the
background refresh finished, since the refresh runs on the same request.

### GatewayRequestSummary

The summary carries no headers, no bodies, and no query string, because those can hold credentials. It does carry
the client address for the application's own records; Switchboard never logs it from here.

| Property | Meaning |
|---|---|
| `RequestId` | The request ID, also sent to the client and origin as `x-sb-request-id` |
| `TraceId` | The W3C trace ID of the request's spans, or null when tracing is off |
| `ListenerId`, `EndpointId` | Where it arrived and what it matched (`EndpointId` is null for an unmatched request) |
| `OriginId` | The origin that answered, or the last one tried; null when no origin was tried |
| `Method`, `Path` | As received; `Path` has no query string |
| `OriginPath` | The path sent to the origin on the last attempt, after `RewriteUrls`, the decision's `RewritePath`, and the origin's URL prefix; null when nothing was sent |
| `StatusCode` | What the client got; 499 when the client left before a response started |
| `StartedUtc`, `DurationMs`, `TimeToFirstByteMs` | When it arrived and how long it took |
| `BytesIn`, `BytesOut` | Body bytes each way (for a WebSocket tunnel, the bytes through the tunnel; for an event stream transform, the bytes sent to the client) |
| `RequestBodyBytesForwarded` | 7.3.0: bytes a request body filter handed to the origin; null when no filter ran |
| `ClientIp` | The resolved client address, after `Forwarding.TrustedProxies` |
| `Identity` | The authenticated identity, from built-in authentication, the legacy callback, or the decision |
| `ResponseSource` | Who answered, as in analytics: `Origin`, `Cache`, `Hook`, or the policy (`IpFilter`, `RateLimited`, `Timeout`, `NoOrigin`, ...) |
| `ErrorCategory` | Why Switchboard answered or ended the request itself, or null |
| `IsWebSocket`, `TunnelDurationMs` | Whether it was an upgrade, and how long the tunnel was open |
| `HistoryTags` | The decision's history tags, whether or not request history keeps the request |
| `State` | The decision's `State`, handed back unchanged; the summary's JSON leaves it out |

`ErrorCategory` uses the `policy` values of `switchboard_gateway_rejections_total`: `no_route`, `host_mismatch` and
`predicate_mismatch` (an unmatched request whose host or match conditions ruled the endpoints out), `ip_filter`,
`maintenance`, `http10_blocked`, `auth`, `rate_limit`, `origin_capacity`, `body_too_large`,
`bad_content_encoding`, `pinned_unavailable`, `timeout`, `no_origin`, `relay_failed`, `upgrade_unsupported`,
`hook_error`, `hook_timeout`, `hook_not_registered`, `response_unbufferable`, `cors_preflight_rejected`,
`not_cached`, `affinity_store_unavailable` (7.2.0), `request_body_rejected` (7.3.0), `response_rule_forward_failed`
and `redirect_invalid` (7.4.0), and `exception`. A client that went away is `client_disconnected`
(`GatewayRequestSummary.ClientDisconnectedCategory`). A decision's `Respond` is not an error and has no category,
and neither does a status an origin sent: an origin's 500 is `StatusCode` 500 with source `Origin` and no category.
A CORS preflight Switchboard answered is reported with source `Cors`, allowed or not; only a refused one has the
category `cors_preflight_rejected`. An `OPTIONS` request that no endpoint serves is reported with source `NoRoute`
and no category.

`State` and `HistoryTags` come from the decision the hook returned, `Continue` or `Respond`. When the hook failed,
or no hook ran, both are null. That is why the sample sets `State` on its refusals as well: a tenant's 403 or 404
counts against that tenant, and only a request with no usable token counts as anonymous.

### TcpSessionSummary

One per connection a TCP listener accepted: relayed, served by a session handler, or closed at accept (no
endpoint, the IP filter, a refused PROXY header, the connection limit, a handler key with no factory, no origin).
It has the same facts as the TCP session history record, whether or not the history policy keeps the record.

| Property | Meaning |
|---|---|
| `ConnectionId` | The connection GUID (the history record's `ConnectionGUID`, and `TcpSessionContext.ConnectionId`) |
| `ListenerId`, `EndpointId` | Where it arrived and which TCP endpoint served it |
| `HandlerKey` | The endpoint's `Handler` key when one is named, else null |
| `OriginId`, `ConnectAttempts` | The last origin connected, and how many dials it took |
| `ClientAddress`, `ClientPort` | The client: from the load balancer's PROXY header when the listener accepted one, else the socket peer |
| `PeerAddress`, `ProxyProtocolReceived` | The balancer's address when a PROXY header was read |
| `SniHostname` | The TLS server name, when SNI capture saw one |
| `ConnectedUtc`, `ClosedUtc`, `DurationMs` | Timing |
| `BytesFromClient`, `BytesToClient` | Bytes each way (for a handler session, what the handler read and wrote) |
| `CloseReason`, `Outcome` | Why it closed, and the outcome group |
| `State` | The handler's `TcpSessionContext.State` when the session ended; null for the relay |

### The queue, drops, and shutdown

Both callbacks share one queue of `CompletionQueueCapacity` summaries. The queue is created when the first summary
arrives, and its capacity is read then; changing `CompletionQueueCapacity` afterwards applies to the next daemon.

When the callback falls behind and the queue is full, new summaries are dropped and counted on
`switchboard_completion_dropped_total` (`kind` `request` or `tcp_session`); Switchboard never makes a request wait
for room. Every request therefore yields exactly one summary or one counted drop, and a metering application can
reconcile its records against the two. A callback that does real work, such as a database insert or a network
call, should hand the summary to a queue of its own and return; the sample only increments counters.

A callback that throws is logged with the request ID or connection ID and the exception type, never the message or
the summary, and counted; the summary is not retried. `StopAsync` waits for in-flight requests and connections, and
then gives the queue up to `Shutdown.DrainTimeoutMs` to empty, so the summaries of the last requests are delivered
before it returns. `Dispose` does the same for anything that ended later (TCP connections closed at disposal). A
summary still queued when that time runs out, or one that arrives after disposal, is counted as dropped. The sample
prints its counters after `StopAsync`, so they include the last requests.

## Origins and drain

A host that turns the management API off still needs what it offered for origins, usually to restart a backend
without failing requests. `daemon.Origins` (`SwitchboardOrigins`) provides it in process:

| Member | What it does |
|---|---|
| `List()` | Every running origin with its health snapshot and its drain snapshot (in-flight requests, open TCP connections and WebSockets, deadline, idle), DNS instances included |
| `GetDrainStatusAsync(id)` | The body of `GET /origins/{id}/drain`; null when there is no such origin |
| `DrainAsync(id)`, `UndrainAsync(id)` | The same as `POST /origins/{id}/drain` and `/undrain`; `KeyNotFoundException` when there is no such origin |
| `DrainAsync(id, options)` | A drain with `OriginDrainOptions` (7.2.0), the same as `POST /origins/{id}/drain` with a body: one deadline for pins, TCP sessions, and WebSockets |
| `WaitForIdleAsync(id, token)` | Returns once nothing is in flight on the origin; polls every `IdlePollIntervalMs` (default 100, 10 to 10,000) |

An `id` is whatever the API accepts: the origin's GUID, its identifier, or the identifier of an instance expanded
from DNS (`origin@address`). The management API's drain routes call these same methods, so the two never disagree.

A drain without options leaves three timers in charge, none of them yours: pins held by learned or cookie affinity
move after each endpoint's `Affinity.DrainTimeoutMs`, TCP sessions close after each TCP endpoint's `DrainTimeoutMs`,
and WebSockets are never closed, so a long-lived subscription keeps the origin busy and `WaitForIdleAsync` never
returns. Since 7.2.0 one `OriginDrainOptions` settles all three:

| Member | Default | What it does |
|---|---|---|
| `DeadlineMs` | null | Milliseconds from the drain start after which pins move and TCP sessions (and, with `CloseWebSockets`, WebSockets) close, whatever the endpoints say. 0 to 3,600,000, clamped. Null keeps the per-endpoint timers |
| `CloseWebSockets` | false | Close the WebSockets on the origin, its DNS instances, and its `HealthFrom` followers at the deadline: intercepted connections get a close frame with `WebSocketCloseCode`, tunnels are closed on both sides. Without `DeadlineMs`, each WebSocket closes at its endpoint's `Affinity.DrainTimeoutMs` |
| `WebSocketCloseCode` | 1001 | Close code for intercepted connections (going away, so clients reconnect elsewhere). 1000 to 4999, clamped; a code a close frame cannot carry throws `ArgumentOutOfRangeException` |

The options are stored with the drain, so every Switchboard instance on the database applies the same deadline,
measured from the same stored start time. They apply when the drain starts: draining a draining origin changes
nothing, so undrain first to change them. Undraining before the deadline cancels the closes still pending.
`OriginDrainStatus.DeadlineUtc` reports the deadline and `WebSocketConnections` the WebSockets still open (they also
count in `InFlightRequests`, which is why a drain that closes them lets `WaitForIdleAsync` return). You no longer
need to walk `GetWebSocketConnections` on every instance at a deadline of your own; keep that for closing particular
connections, as in [Closing a connection from the application](#closing-a-connection-from-the-application).

The sample's `POST /admin/origins/{id}/drain` drains with a 2 second deadline that closes WebSockets, then waits a
bounded time for the origin to go idle:

<!-- example: drain -->
```csharp
private static async Task<OriginDrainStatus> DrainAsync(SwitchboardDaemon daemon, string originId, CancellationToken token)
{
    // One deadline for everything on the origin: pins move, and TCP sessions and WebSockets close, at DrainDeadlineMs.
    OriginDrainOptions options = new OriginDrainOptions { DeadlineMs = DrainDeadlineMs, CloseWebSockets = true };
    OriginDrainStatus status = await daemon.Origins.DrainAsync(originId, options, token).ConfigureAwait(false);

    using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
    {
        limit.CancelAfter(DrainWaitMs);
        try
        {
            status = await daemon.Origins.WaitForIdleAsync(originId, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // Still busy after DrainWaitMs: report what is in flight; the drain stays in force.
            status = await daemon.Origins.GetDrainStatusAsync(originId, token).ConfigureAwait(false) ?? status;
        }
    }

    return status;
}
```

`WaitForIdleAsync` does not drain anything by itself. Call `DrainAsync` first, or new requests keep the origin busy
for as long as traffic lasts. Process shutdown has its own budget, `Shutdown.DrainTimeoutMs`; set
`Shutdown.CloseWebSocketsAtDrainTimeout` to close the WebSockets still open when it ends instead of dropping them
with the listeners. It counts what this daemon has in flight, so with several Switchboard instances in
front of the node, wait on each. A drain made in process is stored in the database exactly like one made through
the API, so every Switchboard instance on that database applies it on its next reload; an instance expanded from
DNS is never stored, and its drain holds only on the daemon that made it. Undraining a node that has not passed a
health check since its restart is safe: an unhealthy origin gets no traffic, drained or not, and it rejoins once its
checks pass. The sample has a single HTTP origin, so while it is drained its tenant routes answer `502`; a real
deployment drains one of several.

### Learned affinity in process

An endpoint with `Affinity.LearnFromResponseHeader` remembers which origin issued a session
([POLICIES.md, Learned affinity](POLICIES.md#learned-affinity)), and only a proxied `DELETE`, an unavailable origin,
or the end of the entry's lifetime removes that memory. A host that ends or revokes sessions itself (after its own
authorization check fails, or on logout) or creates them out of band uses `daemon.LearnedAffinity`
(`SwitchboardLearnedAffinity`, 7.2.0):

| Member | What it does |
|---|---|
| `LookupAsync(endpointId, value, token)` | The origin identifier recorded for the value, or null (also when the store failed). Does not restart the entry's lifetime |
| `RecordAsync(endpointId, value, originId, ttl, token)` | Records value to origin, replacing any entry for the value, for the endpoint's `LearnedTtlSeconds` or `ttl` when given (1 second to 7 days, `ArgumentOutOfRangeException` outside). False when the origin is draining or the store failed |
| `ForgetAsync(endpointId, value, token)` | Removes the entry, as a proxied `DELETE` does. False when there was none or the store failed |
| `CountSessionsByOrigin()` | This instance's own live sessions by origin: the view of the `AffinitySessions` gauge |

`endpointId` is the endpoint's GUID or identifier. `originId` is a GUID or identifier of one of the endpoint's
origins, or the identifier of one of their instances expanded from DNS (`origin@address`); an origin that has
instances is recorded through one of them, as the gateway does. An unknown endpoint, or an origin the endpoint
cannot select, throws `KeyNotFoundException`; `RecordAsync` on an endpoint that does not learn throws
`InvalidOperationException`. Every member throws `InvalidOperationException` until the daemon has started, because
the store is attached at start; a store failure never throws.

The entries are the gateway's own: the value is digested exactly as for a request header (`SharedStateKeys.Affinity`)
and written to the learned affinity store, so a value recorded here routes the next request that carries it, on
every instance that shares the store ([Shared state from the host](#shared-state-from-the-host)), and a session the
gateway learned from a response can be forgotten here. Leading and trailing white space of a value is ignored.
Values are never logged. A request that uses a recorded entry restarts its lifetime as usual, with the endpoint's
`LearnedTtlSeconds`. An entry recorded here is counted by this instance (`CountSessionsByOrigin`, and
`LocalFallback` routing during a store outage) but not in `switchboard_affinity_learned_total`, which counts values
learned from responses. There is no management API route for this; it is for the embedding application.

## Several instances

Hooks are code, so each process registers its own. Instances that share one database share endpoints, TCP
endpoints, and the keys they name, and every instance must register every key, or the one missing a key fails
closed for it: `503` for that endpoint's requests or WebSocket upgrades, and a reset for that TCP endpoint's
connections. `POST /config/validate` on each instance, or the `HookHandlerNotRegistered` warning in each one's
log, shows which instance is missing what. Everything a hook keeps in memory (the sample's usage counters, for
example) is also per process; aggregate it in your own store if the numbers must add up across instances.
[HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#what-stays-per-instance) lists the hook registry with the other
per-instance state.

Learned affinity and shared rate limits need a store every instance sees: `SharedState.Store` `Redis` or `PepperX`,
or a store the application supplies ([Shared state from the host](#shared-state-from-the-host)). With the `Memory`
store each instance learns sessions on its own, and a session that lands on another instance reaches the wrong
origin.

A TCP handler behind a Layer 4 load balancer gets the real client in `ClientEndPoint` when the listener reads the
balancer's PROXY v2 header (`AcceptProxyProtocol`, `TrustedProxies`); see
[HIGH_AVAILABILITY.md, TCP listeners behind a Layer 4 balancer](HIGH_AVAILABILITY.md#tcp-listeners-behind-a-layer-4-balancer).

## Telemetry for hooks

Every hook reports on three shared metrics, told apart by the `hook` label: `decision`, `response`, `event`,
`chunk` (7.2.0), `request_body` (7.3.0), `websocket`, `tcp_session`, `request_completed`, and `tcp_session_completed`.

| Metric | Labels and values |
|---|---|
| `switchboard_hook_invocations_total{hook,outcome}` | `decision`: `continue`, `respond`, `error`, `timeout`, `cancelled` (the client left; not an error), `not_registered`. `response`: `transform`, `unbufferable`, `error`, `timeout`. `event`: `forward`, `drop`, `unbufferable`, `error`, `timeout`. `chunk` (7.2.0): `forward`, `drop`, `transform`, `unbufferable`, `error`, `timeout`. `request_body` (7.3.0): `pass`, `reject`, `error`, `cancelled`. `websocket`: `forward`, `replace`, `drop`, `reply`, `close`, `error`, `timeout`, `not_registered`. `tcp_session`: `ok`, `error`, `not_registered`. The completion callbacks: `ok`, `error` |
| `switchboard_hook_duration_seconds{hook}` | Time spent in the hook per call. Not recorded for `tcp_session`, whose time is on `switchboard_tcp_connection_duration_seconds` |
| `switchboard_hook_errors_total{hook,reason}` | `exception`, `timeout`, `invalid_decision`, `invalid_response`, `event_too_large`, `item_too_large` (7.2.0, a stream line or emitted item over the limit), `invalid_verdict`, `invalid_length` (7.3.0, an `Inspect` filter changed the length), `not_registered`, `cancelled` (transforms and interceptors; the decision hook counts a client that left as outcome `cancelled` only), as in each hook's failure table |
| `switchboard_gateway_rejections_total{policy}` | `hook_respond` (a `Respond` of 400 or more; a 2xx or 3xx answer is a completed request), `hook_error`, `hook_timeout`, `hook_not_registered`, `response_unbufferable`, `affinity_store_unavailable` (7.2.0, learned affinity `Reject503`), `request_body_rejected` (7.3.0, a request body filter refused the body) |
| `switchboard_ws_messages_intercepted_total{direction,verdict}` | Verdicts `forward`, `replace`, `drop`, `reply`, `close`, `error`, `too_large`, `over_budget` (7.2.0, the buffer budget was full; closed with 1013) |
| `switchboard_tcp_handler_sessions_total{outcome}` | `closed`, `error`, `reset`, `no_origin`, `stopped`, `not_registered` |
| `switchboard_tcp_connections_total{outcome}` | `handled` for a handler session, `handler_not_registered` for a key with no factory |
| `switchboard_completion_dropped_total{kind}` | `request`, `tcp_session` |
| `switchboard_response_mode_resolved_total{endpoint,requested,resolved}` | 7.2.0: the mode each transformed response went through (`HeadersOnly`, `Buffered`, `EventStream`, `Stream`, or `Unbufferable`) |
| `switchboard_hook_buffer_bytes`, `switchboard_hook_buffer_rejections_total{kind}` | 7.2.0: bytes held for hooks and transforms now, and reservations refused by `HookBuffers.MaxTotalBytes` ([Memory](#memory)) |

Labels never carry the endpoint, identity, tenant, handler key, or `State`. Each decision, response, and event
call, and each WebSocket message, has a child span of the request span (`hook decision`, `hook response`,
`hook event`, `hook chunk`, `hook request_body` (one per filtered body, with the bytes in and out), `hook websocket`) with its status set to Ok or Error; each TCP handler session has a
`hook tcp_session` span under the accept span. The completion callbacks have no spans, because they run after the
request's spans ended; correlate through `TraceId`. In analytics, a `Respond` answer and a request body filter's rejection have response source `Hook`, a
hook failure is `NoOrigin` (or `Timeout` for a timeout), and TCP handler sessions end with close reasons
`HandlerClosed` or `HandlerError`. The Grafana dashboards have a row each: "33 Policies and security" for the
decision hook and the completion callbacks, "12 HTTP gateway" for response, event, and chunk transforms, response
modes, and the hook buffer budget, "13 WebSockets, SSE, and gRPC" for interception, and the TCP overview for session
handlers.

## Security checklist

Go through this list before an embedding application ships. The sample follows every item.

- Turn the management API off (`Management.Enable = false`), or set `Management.AdminToken` to a secret of your
  own. With `SeedDefaultAdmin = false` the daemon enforces this; a token of only white space counts as not set.
- Construct with `SeedDefaultAdmin = false` unless you want the `admin`/`password` user and the `sbadmin` token in
  your database. The option only stops new seeding: a database that an earlier start seeded keeps both. The start
  then warns that the default user still has the default password and that a credential still accepts the default
  bearer token (the warnings name the account and the credential's GUID, never the secret). Delete them, or change
  the password and revoke the credential.
- Define endpoints that carry hooks in code (`ApplyConfigurationAsync`) or in the settings file, not through the
  management API alone. Anyone with management access can change or remove the `Hooks` policy of an endpoint
  created through the API, and so turn off a decision hook that enforces your tenant checks, or point the endpoint
  at a different handler key; endpoints applied in code or loaded from the settings file are refused (`409`). If
  the management API stays on, limit who holds admin credentials, and treat `Hooks` changes as security-relevant.
- Construct with `SettingsFilePath = null` when your configuration lives in code, so nothing reads a stray
  `sb.json` from the working directory or writes one.
- Provide `Management.SecretEncryptionKey` from your own secret store if credential tokens must stay revealable
  across restarts; never use the all-zero demo key from the sample settings files. Keep your own secrets (the
  sample's tokens and admin token are sample values) out of source code.
- Assign every callback, and register every decision handler, WebSocket interceptor, and TCP session handler key
  your configuration names, before `StartAsync`. Treat a `HookHandlerNotRegistered` warning as a defect: such an
  endpoint answers 503, or resets TCP connections, until the key is registered.
- If a decision hook rewrites requests on a cached endpoint, let those requests bypass the cache (the default) or
  set `CacheVaryKey` to exactly what the rewrite depends on. A key broader than that would share one caller's
  response with another.
- Treat a request body filter as part of the request path. Never log the bytes it reads, keep the rejection body to
  what the client may know, and remember that an `Inspect` filter holds back bytes, not the request: the origin
  receives everything before the held bytes, so a filter that must keep an unverified body from the origin entirely
  has to hold all of it (and reserve the memory with `TryReserveBuffer`), or the origin must discard an upload that
  did not complete. An origin never sees the end of a refused body.
- Strip what the origin must not see. Remove the client's credentials with `RemoveHeader`, replace a query that
  carried a token with `RewriteQuery`, and remember that blocked headers win over `SetHeaders`.
- Keep hooks fast and bounded. Each has a timeout (`HookTimeoutMs`, `Hooks.DecisionTimeoutMs`), a hook that fails
  closes the request or connection, and a completion callback that blocks fills its queue so summaries are
  dropped. Pass the hook's token to every call it makes.
- Never log `State`, `GatewayDecisionContext.Headers`, request or response bodies, WebSocket payloads, or what a TCP
  handler reads. Switchboard never logs any of them, or identities a hook returns; keep your own hook code to the
  same rule. Error bodies a hook sends should not echo the input either.
- Decide what request history may keep. `RequestHistory` captures headers and, when enabled, bodies; header values
  pass through the secret redactor, bodies do not. Set `CaptureBodies = false` on decisions for requests that carry
  personal data, or turn history off when the completion callbacks keep your records.
- Treat completion summaries as personal data where your rules say so: they carry the client address and the
  identity.
- Turn `Logging.ConsoleLogging` off if your process owns standard output. Library code writes nothing to standard
  output itself; with console logging off, nothing at all reaches it.

## Performance

Measured on the maintainer's machine (Apple M5 Max, .NET 10.0.14) in four rounds plus a same-session comparison
with v7.0.1. Each hook was assigned and did nothing, so the numbers are what Switchboard spends calling it; your own
hook's work comes on top. The method and every number are in [`BENCHMARKING.md`](BENCHMARKING.md#hook-overhead-710)
and [`benchmarks/RESULTS.md`](../benchmarks/RESULTS.md#hook-overhead-710).

| Hook | Cost |
|---|---|
| None assigned | Nothing measurable against v7.0.1: HTTP closed loop at 64 workers 35,908 and 36,625 req/s against 34,924 and 37,003; TCP relay -1.0% connections per second and +1.2% round trips per second in the same session |
| Decision hook returning `Continue()` | About 2 to 3 microseconds at p50 |
| 4 KiB request body buffered for the hook, plus a `Buffered` response transform at 4 KiB | About 6 to 7 microseconds at p50; 3.3% fewer requests per second at 64 workers |
| WebSocket interceptor forwarding every message | Nothing measurable (1 KiB messages, 1 and 16 connections) |
| TCP session handler that dials and calls `TcpRelay.PumpAsync` | Nothing measurable: within 0.3% of the byte relay in throughput and connections per second |
| `RequestCompleted` and `TcpSessionCompleted` returning at once | Nothing measurable |
| Inbound PROXY v2 on a TCP listener | About 0.035 ms per new connection and 5.4% of the new-connection rate; nothing on open connections |

Since 7.2.2 the TCP relay and the streams a TCP session handler gets allocate nothing per read or write, also when
the read has to wait for data (each waiting read allocated about 180 bytes before).

### Memory

Every byte a hook inspects is held in memory: a request body read for the decision hook, a response read for a
`Buffered` transform, the one pending event or line of a stream, and a WebSocket message being reassembled. Each
limit applies per request or per message, and since 7.2.0 each goes up to 256 MiB, so 100 requests with a 100 MiB
body each can ask for about 10 GB at once. Size the limits for the bodies you expect, not the largest possible,
and set a budget for the total with `SwitchboardSettings.HookBuffers.MaxTotalBytes` (for example
`1024L * 1024 * 1024` for 1 GiB across all hook buffers of the daemon):

- The budget is per `SwitchboardDaemon` and read when it starts; `0` (the default) means no limit. Settings
  files and `PUT /settings` take it as `HookBuffers` (restart required).
- Space is reserved before the bytes are read and released when the request, item, or message is done, whatever
  the outcome. Nothing waits for space: a reservation that does not fit is refused at once. The decision hook sees
  `OverBudget`, a buffered response follows `OnUnbufferableResponse`, an event or line fails the stream as one over
  the item limit, and a WebSocket closes with `1013`.
- Watch `switchboard_hook_buffer_bytes` (bytes reserved now, summed over the daemons of the process) and
  `switchboard_hook_buffer_rejections_total` (by `kind`: `decision_body`, `response`, `event`, `line`,
  `websocket`, and since 7.3.0 `request_filter` for a request body filter's output and `TryReserveBuffer`). Rejections mean the budget is too small for the traffic, or a few clients are sending very large
  bodies.
- `POST /config/validate` and `ApplyConfigurationAsync` report the warning `LargeHookBuffer` for an endpoint whose request
  body or WebSocket message limit is above 64 MiB while no budget is set.
- The budget counts the raw bytes held for the hook. Copies your own code makes (a parsed JSON document, a
  decoded string, a replacement body) come on top.
- `HookBufferSettings.MaxMaxTotalBytes`, `EndpointHooksPolicy.MaxDecisionBodyLimitBytes`,
  `EndpointHooksPolicy.MaxWebSocketMaxMessageBytes`, and `GatewayDecision.MaxResponseBufferLimitBytes` are `const`
  fields, so their values are compiled into your assembly. Recompile against 7.2.0 to see the new maxima.
