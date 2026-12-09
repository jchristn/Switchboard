# Embedding Switchboard

Hooks for applications that run Switchboard in their own process (`SwitchboardDaemon` from `Switchboard.Core`).

## TCP session handlers

By default a TCP endpoint relays bytes: Switchboard picks an origin when a client connects and copies bytes both
ways until one side closes. A TCP session handler (v7.1.0) takes over each connection of a TCP endpoint instead.
It reads and writes the client itself, decides when to open origin connections and how many, can reconnect when
an origin goes away, and can hand the rest of the session to the relay. Typical uses: answer a protocol's login
(a Redis `AUTH`, a password line) at the gateway and use the gateway's own credentials toward the origin, or keep a
long-lived subscription alive across an origin failure.

### Wiring

1. Implement `ITcpSessionHandlerFactory` and `ITcpSessionHandler` (namespace `Switchboard.Core.Tcp`).
2. Register the factory under a key in `SwitchboardCallbacks.TcpSessionHandlers`.
3. Set the TCP endpoint's `Handler` to that key (in `sb.json`, `PUT /tcp-endpoints/{id}`, or code).

```csharp
using (SwitchboardDaemon sb = new SwitchboardDaemon(settings))
{
    sb.Callbacks.TcpSessionHandlers["resp-auth"] = new RespAuthFactory(password);
    // ... run until shutdown
}
```

```json
"TcpEndpoints": [
  { "Identifier": "resp", "Listener": "resp", "OriginServers": [ "redis-1", "redis-2" ], "Handler": "resp-auth" }
]
```

- **Keys** are case-sensitive, up to 64 characters, with no white space (`TcpEndpointHandlerInvalid` otherwise).
  `Handler` null (the default) keeps the plain relay.
- **Registration** may happen at any time: `TcpSessionHandlers` is a thread-safe dictionary, read when each
  connection is accepted. Adding, replacing, or removing a factory, or assigning a new `SwitchboardDaemon.Callbacks`,
  applies to the next connection. Sessions already running keep their handler.
- **Fail closed**: when an endpoint's key has no registered factory, each connection is reset at accept and
  recorded with the close reason `HandlerError` (connections outcome `handler_not_registered`). The first such
  connection logs a warning naming the endpoint and key; `POST /config/validate` reports `HookHandlerNotRegistered`
  for the endpoint (field `Handler`). A factory that throws or returns null, and a handler that throws, also reset the
  client with `HandlerError`.
- The dashboard shows the key read-only on the TCP endpoint form, with the hint "Set by the embedding application".

### The factory and the handler

```csharp
public interface ITcpSessionHandlerFactory
{
    ITcpSessionHandler Create(TcpSessionContext context);
}

public interface ITcpSessionHandler
{
    Task RunAsync(TcpSessionContext context, CancellationToken token);
}
```

`Create` is called once per accepted connection, possibly from many threads at once, after the inbound PROXY
header (when the listener accepts one), the endpoint's IP filter, and the listener's connection limit. The session
lasts as long as `RunAsync`. A handler that also implements `IAsyncDisposable` or `IDisposable` is disposed after
`RunAsync` ends.

`token` is cancelled when the proxy closes the connection: the endpoint's `IdleTimeoutMs` (no byte in either
direction on the client or any origin stream) or `MaxConnectionLifetimeMs`, a drain deadline, or shutdown. Return
promptly when it is cancelled. A handler still running one second later has its sockets reset so its reads and
writes fail, and after five more seconds the session is recorded without waiting for it.

### TcpSessionContext

| Member | Description |
|---|---|
| `ConnectionId` | The connection's GUID, the `ConnectionGUID` of its TCP session record |
| `ListenerId`, `EndpointId`, `HandlerKey` | The TCP listener, the TCP endpoint, and the key the factory is registered under |
| `ClientStream` | The client connection. Bytes a `V2Optional` listener read while looking for a PROXY header come first. Reads and writes are counted as the session's bytes from and to the client |
| `ClientEndPoint` | The client: the address in the load balancer's PROXY header when one was read, else the socket peer |
| `PeerEndPoint` | The socket peer (the load balancer when a PROXY header was read) |
| `LocalEndPoint` | The address the client connected to (the header's destination when one was read) |
| `ProxyProtocolReceived` | True when the listener read a PROXY v2 header from a trusted peer |
| `Sni` | The TLS server name of the client's ClientHello, when `Listeners.Tcp[].CaptureSni` is on and the handler has read it |
| `DrainToken` | Cancelled when a drain of the endpoint, an origin of this session, or the listener starts, before the connection is closed |
| `DrainDeadlineUtc` | When a started drain will close the connection; null otherwise |
| `ConnectAttempts` | Origins dialed so far, failover included |
| `State` | Free for the handler (for example the authenticated user). Switchboard never reads, logs, or stores it |
| `DialOriginAsync(token)` | Open a connection to an origin of the endpoint (below) |

### Dialing origins

`DialOriginAsync` picks an origin the way the relay does: the endpoint's `LoadBalancing`, skipping unhealthy,
ejected, draining, and full (`MaxParallelRequests`) origins, `ConnectTimeoutMs` per origin with failover to the
next, and passive ejection on failures. When the endpoint's `ProxyProtocol` is `V2`, the PROXY header (with the
client from `ClientEndPoint`) is sent before the connection is returned. It may be called as many times as the
handler needs, for example to reconnect after an origin stops.

It returns a `TcpOriginConnection`: `Stream`, `OriginId`, `OriginEndPoint`, and `IsClosed`. Dispose it to close the
origin connection and give back the origin's connection slot; connections still open when the session ends are
closed for the handler. When no origin can be reached it throws `TcpOriginDialException`, whose `Reason` is the
close reason (`ConnectRefused`, `ConnectTimeout`, `DnsError`, or `NoHealthyOrigin`). A handler that lets it escape
ends the session with that reason. After the session ends, `DialOriginAsync` throws `ObjectDisposedException`.

### Relaying with TcpRelay.PumpAsync

```csharp
public static Task<TcpCloseReasonEnum> PumpAsync(Stream client, Stream origin, CancellationToken token = default);
```

Copies both directions until both have ended, with the same code the plain relay uses: when one side finishes
sending (FIN), the other side's sending is shut down and the opposite direction continues; a reset or error on
either side aborts both. It returns `ClientFin` or `OriginFin` (the side that finished first) after a clean end,
and throws `IOException` after a reset (`OperationCanceledException` when `token` is cancelled). It works on any
pair of streams; on `ClientStream` and a `TcpOriginConnection.Stream` the session records the relay's end as its
close reason.

### Example: a password line, then relay

```csharp
public sealed class PasswordFactory : ITcpSessionHandlerFactory
{
    public ITcpSessionHandler Create(TcpSessionContext context) => new PasswordHandler();
}

public sealed class PasswordHandler : ITcpSessionHandler
{
    public async Task RunAsync(TcpSessionContext ctx, CancellationToken token)
    {
        string? line = await ReadLineAsync(ctx.ClientStream, token).ConfigureAwait(false);
        if (line != "PASSWORD " + Expected)
        {
            await ctx.ClientStream.WriteAsync(Encoding.ASCII.GetBytes("-ERR\n"), token).ConfigureAwait(false);
            return; // HandlerClosed; the client reads the reply, then end of stream
        }

        await ctx.ClientStream.WriteAsync(Encoding.ASCII.GetBytes("+OK\n"), token).ConfigureAwait(false);
        await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token).ConfigureAwait(false))
        {
            await TcpRelay.PumpAsync(ctx.ClientStream, origin.Stream, token).ConfigureAwait(false);
        }
    }
}
```

The test suite has a fuller example: `src/Test.Shared/Harness/RespAuthHandler.cs` and `RespAuthSession.cs` answer
Redis `AUTH` at the gateway, relay every other command, track `SUBSCRIBE` channels, and on an origin failure dial
the next origin and subscribe again.

### What still applies

The listener's `MaxConnections`, inbound PROXY header, and SNI capture; the endpoint's `IpFilter`, idle and
lifetime limits, and draining (the connection closes with a FIN at the drain deadline, `Drained`); TCP session
history and its sampling (`History`); and the TCP metrics. For a handler session:

- **History**: `BytesFromClient` and `BytesToClient` count what the handler read from and wrote to `ClientStream`;
  `OriginIdentifier` is the last origin dialed; `ConnectAttempts` counts every dial. The close reason is the
  relay's end when the handler finished with `PumpAsync`, `HandlerClosed` when it returned on its own (outcome
  `Clean`), `HandlerError` when it failed (`ResetOrTimeout`), `ClientRst` or `OriginRst` when a stream it used was
  reset, the dial's reason when a dial failure escaped, or the proxy's reason (`IdleTimeout`, `LifetimeExceeded`,
  `Drained`, `ShutDown`).
- **Metrics**: `switchboard_tcp_connections_total` counts the connection as `handled`.
  `switchboard_tcp_handler_sessions_total` (`outcome`: `closed`, `error`, `reset`, `no_origin`, `stopped`,
  `not_registered`) counts each session when it ends. `switchboard_hook_invocations_total` and
  `switchboard_hook_errors_total` (`hook="tcp_session"`, `reason` `exception` or `not_registered`) count handler
  runs and failures. `switchboard_tcp_bytes_total` counts the client stream's bytes (without an `origin` label,
  since a session may use several origins); dials record the connect duration, connect failures, and failovers as
  for a relayed connection; the connection duration has the close reason and the last origin.
- **Tracing**: each session has a `hook tcp_session` span (listener, endpoint, connection GUID, close reason,
  handler outcome, and last origin) under the accept span. Exceptions are logged with their type only; the client stream, `State`, and anything the handler reads
  are never logged.
- **Draining**: watch `DrainToken` to tell the client to reconnect elsewhere (for example a protocol's redirect or
  goodbye message) and return before `DrainDeadlineUtc`; a handler that returns ends with `HandlerClosed` and a
  FIN. A handler that ignores it is closed at the deadline.
