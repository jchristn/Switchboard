#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Buffers;
    using System.Diagnostics;
    using System.IO;
    using System.Net.WebSockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Relays one intercepted WebSocket connection message by message (plan item E7). After the 101 exchange the client
    /// stream is wrapped as the server side of a <see cref="WebSocket"/> and the origin stream as the client side, so .NET
    /// does the framing, masking, fragmentation, ping and pong, and close handshakes. Each complete text or binary message
    /// (reassembled into pooled buffers, up to the endpoint's limit) goes to the <see cref="IWebSocketInterceptor"/>, and
    /// its verdict is applied before the next message of that direction is read. A message over the limit closes both
    /// sides with 1009; one the hook buffer budget cannot hold (7.2.0) closes both sides with 1013; an interceptor failure
    /// closes both sides with 1011 (D4). Also the connection's <see cref="IWebSocketConnectionHandle"/>. Thread-safe.
    /// </summary>
    internal sealed class WebSocketMessageRelay : IWebSocketConnectionHandle
    {
        #region Public-Members

        /// <inheritdoc />
        public string ConnectionId { get; }

        /// <inheritdoc />
        public string EndpointId { get; }

        /// <inheritdoc />
        public string? ListenerId { get; }

        /// <inheritdoc />
        public string OriginId { get; }

        /// <inheritdoc />
        public string? Identity { get; }

        /// <inheritdoc />
        public object? State { get; }

        /// <inheritdoc />
        public DateTime OpenedUtc { get; }

        /// <inheritdoc />
        public bool IsOpen
        {
            get => !_Completed.Task.IsCompleted;
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Size of the receive buffer each direction holds between messages, in bytes. A larger message grows the buffer
        /// up to the limit, and it shrinks back after that message.
        /// </summary>
        internal const int InitialBufferBytes = 4096;

        /// <summary>
        /// Time a close handshake gets before the sockets are aborted.
        /// </summary>
        internal static readonly TimeSpan CloseHandshakeTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Interval of the unsolicited pongs each side sends to keep idle connections (and middleboxes) alive.
        /// </summary>
        internal static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The note recorded in request history when the interceptor failed.
        /// </summary>
        internal const string InterceptorFailedNote = "WebSocket interceptor failed; closed with 1011";

        /// <summary>
        /// The note recorded in request history when a message was over the limit.
        /// </summary>
        internal const string TooLargeNote = "WebSocket message over Hooks.WebSocketMaxMessageBytes; closed with 1009";

        /// <summary>
        /// The note recorded in request history when the hook buffer budget could not hold a message (7.2.0).
        /// </summary>
        internal const string OverBudgetNote = "WebSocket message over the hook buffer budget (HookBuffers.MaxTotalBytes); closed with 1013";

        #endregion

        #region Private-Members

        private readonly string _Header = "[WebSocketMessageRelay] ";
        private readonly int _MaxMessageBytes;
        private readonly int _HookTimeoutMs;
        private readonly int _IdleTimeoutMs;
        private readonly LoggingModule? _Logging;
        private readonly HookBufferBudget? _HookBuffers;
        private readonly object _Lock = new object();
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly TaskCompletionSource _Completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _ClientSend = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _OriginSend = new SemaphoreSlim(1, 1);

        private WebSocket? _Client = null;
        private WebSocket? _Origin = null;
        private IWebSocketInterceptor? _Interceptor = null;
        private int _Closing = 0;
        private int _PendingCloseCode = 0;
        private string? _PendingCloseReason = null;
        private string? _Note = null;
        private long _LastActivity = Environment.TickCount64;
        private long _FromClient = 0;
        private long _FromOrigin = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="connectionId">Connection identifier (the upgrade's request ID).</param>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="listenerId">Listener identifier; may be null.</param>
        /// <param name="originId">Origin identifier.</param>
        /// <param name="identity">Identity; may be null.</param>
        /// <param name="state">Decision state; may be null.</param>
        /// <param name="maxMessageBytes">Largest message handed to the interceptor.</param>
        /// <param name="hookTimeoutMs">Time each interceptor call gets.</param>
        /// <param name="idleTimeoutMs">Close after this long without traffic; zero disables.</param>
        /// <param name="logging">Logging; may be null.</param>
        /// <param name="hookBuffers">Hook buffer budget the message buffers are reserved from (7.2.0); null reserves nothing.</param>
        internal WebSocketMessageRelay(
            string connectionId,
            string endpointId,
            string? listenerId,
            string originId,
            string? identity,
            object? state,
            int maxMessageBytes,
            int hookTimeoutMs,
            int idleTimeoutMs,
            LoggingModule? logging,
            HookBufferBudget? hookBuffers = null)
        {
            ConnectionId = connectionId ?? throw new ArgumentNullException(nameof(connectionId));
            EndpointId = endpointId ?? throw new ArgumentNullException(nameof(endpointId));
            ListenerId = listenerId;
            OriginId = originId ?? throw new ArgumentNullException(nameof(originId));
            Identity = identity;
            State = state;
            OpenedUtc = DateTime.UtcNow;
            _MaxMessageBytes = Math.Clamp(maxMessageBytes, EndpointHooksPolicy.MinWebSocketMaxMessageBytes, EndpointHooksPolicy.MaxWebSocketMaxMessageBytes);
            _HookTimeoutMs = Math.Max(1, hookTimeoutMs);
            _IdleTimeoutMs = Math.Max(0, idleTimeoutMs);
            _Logging = logging;
            _HookBuffers = hookBuffers;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task CloseAsync(int code, string? reason, CancellationToken token = default)
        {
            WebSocketVerdict.CheckClose(code, reason);
            if (!IsOpen) return;
            await CloseBothAsync(code, reason).ConfigureAwait(false);
            await _Completed.Task.WaitAsync(token).ConfigureAwait(false);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Start closing both sides with this code and reason without waiting (shutdown). Does nothing once a close has
        /// started.
        /// </summary>
        internal void BeginClose(int code, string? reason)
        {
            _ = CloseBothAsync(code, reason);
        }

        /// <summary>
        /// Run the relay until both sides have closed. Never throws.
        /// </summary>
        /// <param name="client">Client connection stream.</param>
        /// <param name="origin">Origin connection stream.</param>
        /// <param name="originPrefix">Bytes the handshake read past the origin's response head; may be empty.</param>
        /// <param name="subProtocol">Negotiated subprotocol, or null.</param>
        /// <param name="factory">Interceptor factory.</param>
        /// <param name="context">Context handed to the factory.</param>
        /// <param name="result">Tunnel result to fill in: byte counts, idle close, and a note for history.</param>
        /// <param name="onBytes">Called with the direction (true for client to origin) and count of every read; may be null.</param>
        /// <returns>Task.</returns>
        internal async Task RunAsync(
            Stream client,
            Stream origin,
            byte[] originPrefix,
            string? subProtocol,
            IWebSocketInterceptorFactory factory,
            WebSocketInterceptorContext context,
            TunnelResult result,
            Action<bool, long>? onBytes)
        {
            try
            {
                WebSocketRelayStream clientSide = new WebSocketRelayStream(client, null, n =>
                {
                    Interlocked.Add(ref _FromClient, n);
                    Interlocked.Exchange(ref _LastActivity, Environment.TickCount64);
                    onBytes?.Invoke(true, n);
                });
                WebSocketRelayStream originSide = new WebSocketRelayStream(origin, originPrefix, n =>
                {
                    Interlocked.Add(ref _FromOrigin, n);
                    Interlocked.Exchange(ref _LastActivity, Environment.TickCount64);
                    onBytes?.Invoke(false, n);
                });

                WebSocket clientSocket = WebSocket.CreateFromStream(clientSide, new WebSocketCreationOptions
                {
                    IsServer = true,
                    SubProtocol = subProtocol,
                    KeepAliveInterval = KeepAliveInterval
                });
                WebSocket originSocket = WebSocket.CreateFromStream(originSide, new WebSocketCreationOptions
                {
                    IsServer = false,
                    SubProtocol = subProtocol,
                    KeepAliveInterval = KeepAliveInterval
                });

                bool closeRequested;
                lock (_Lock)
                {
                    _Client = clientSocket;
                    _Origin = originSocket;
                    closeRequested = _Closing != 0;
                }

                // A close requested before the sockets existed (shutdown) is sent now; the pumps then only drain.
                if (closeRequested)
                {
                    _ = AbortIfNotClosedAsync();
                    await SendCloseToBothAsync(_PendingCloseCode, _PendingCloseReason).ConfigureAwait(false);
                }
                else
                {
                    CreateInterceptor(factory, context);
                }

                Task clientToOrigin = PumpAsync(true);
                Task originToClient = PumpAsync(false);
                Task idle = _IdleTimeoutMs > 0 ? IdleWatchAsync(_Cts.Token) : Task.Delay(Timeout.Infinite, _Cts.Token);

                Task first = await Task.WhenAny(clientToOrigin, originToClient, idle).ConfigureAwait(false);
                if (first == idle && !idle.IsCanceled)
                {
                    result.IdleClosed = true;
                    await CloseBothAsync(1001, "Idle timeout").ConfigureAwait(false);
                }

                // One side has finished its close (or failed); give the other side the close handshake timeout to finish.
                Task both = Task.WhenAll(clientToOrigin, originToClient);
                if (await Task.WhenAny(both, Task.Delay(CloseHandshakeTimeout)).ConfigureAwait(false) != both) Abort();
                try { await both.ConfigureAwait(false); } catch (Exception) { }

                _Cts.Cancel();
                try { await idle.ConfigureAwait(false); } catch (Exception) { }
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "relay for request " + ConnectionId + " on endpoint " + EndpointId + " ended with " + e.GetType().Name);
                Abort();
            }
            finally
            {
                try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
                await DisposeInterceptorAsync().ConfigureAwait(false);
                _Client?.Dispose();
                _Origin?.Dispose();
                result.BytesFromClient = Interlocked.Read(ref _FromClient);
                result.BytesFromOrigin += Interlocked.Read(ref _FromOrigin);
                string? note = Volatile.Read(ref _Note);
                if (note != null) result.Error = note;
                _Completed.TrySetResult();
            }
        }

        #endregion

        #region Private-Methods

        private void CreateInterceptor(IWebSocketInterceptorFactory factory, WebSocketInterceptorContext context)
        {
            string? failure = null;
            try
            {
                _Interceptor = factory.Create(context);
                if (_Interceptor == null) failure = HookTelemetry.Reason.InvalidVerdict;
            }
            catch (Exception e)
            {
                // D4: the request ID and the exception type only.
                _Logging?.Warn(_Header + "WebSocket interceptor factory threw " + e.GetType().Name + " for request " + ConnectionId + " on endpoint " + EndpointId);
                failure = HookTelemetry.Reason.Exception;
            }

            if (failure == null) return;
            if (failure == HookTelemetry.Reason.InvalidVerdict)
                _Logging?.Warn(_Header + "WebSocket interceptor factory returned null for request " + ConnectionId + " on endpoint " + EndpointId);
            HookTelemetry.End(null, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Error, -1, failure);
            Volatile.Write(ref _Note, InterceptorFailedNote);
            BeginClose(1011, "Internal error");
        }

        private async Task PumpAsync(bool fromClient)
        {
            WebSocket source = fromClient ? _Client! : _Origin!;
            WebSocket destination = fromClient ? _Origin! : _Client!;
            SemaphoreSlim sourceSend = fromClient ? _ClientSend : _OriginSend;
            SemaphoreSlim destinationSend = fromClient ? _OriginSend : _ClientSend;
            string direction = fromClient ? WebSocketInterceptionTelemetry.Direction.ClientToOrigin : WebSocketInterceptionTelemetry.Direction.OriginToClient;
            WebSocketMessageDirectionEnum messageDirection = fromClient ? WebSocketMessageDirectionEnum.ClientToOrigin : WebSocketMessageDirectionEnum.OriginToClient;
            CancellationToken token = _Cts.Token;
            int limit = _MaxMessageBytes + 1;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(InitialBufferBytes);
            bool returnBuffer = true;
            CancellationTokenSource? hookCts = null;
            // SB-5: a buffer grown past its initial size for a large message is reserved from the hook buffer budget before
            // it is used, and released when it shrinks back and when the pump ends.
            using HookBufferLease? lease = _HookBuffers?.Lease(HookBufferTelemetry.Kind.WebSocket);

            try
            {
                while (true)
                {
                    // Read one complete message, growing the buffer up to one byte past the limit.
                    int filled = 0;
                    bool overBudget = false;
                    ValueWebSocketReceiveResult received = default;
                    while (true)
                    {
                        if (filled == buffer.Length)
                        {
                            int size = Math.Min(limit, buffer.Length * 2);
                            if (lease != null && !lease.TryResize(size))
                            {
                                overBudget = true;
                                break;
                            }
                            byte[] larger = ArrayPool<byte>.Shared.Rent(size);
                            Buffer.BlockCopy(buffer, 0, larger, 0, filled);
                            ArrayPool<byte>.Shared.Return(buffer);
                            buffer = larger;
                        }

                        int room = Math.Min(buffer.Length, limit) - filled;
                        received = await source.ReceiveAsync(buffer.AsMemory(filled, room), token).ConfigureAwait(false);
                        if (received.MessageType == WebSocketMessageType.Close)
                        {
                            await ForwardCloseAsync(source, destination, destinationSend).ConfigureAwait(false);
                            return;
                        }

                        filled += received.Count;
                        if (received.EndOfMessage || filled >= limit) break;
                    }

                    bool closing = Volatile.Read(ref _Closing) != 0;
                    IWebSocketInterceptor? interceptor = _Interceptor;

                    if (overBudget)
                    {
                        // The budget cannot hold this message now: close with 1013 (try again later), then read and discard
                        // the rest of it while the close handshake runs.
                        if (!closing)
                        {
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.OverBudget);
                            _Logging?.Warn(_Header + "hook buffer budget cannot hold a WebSocket message (" + direction + ") for request " + ConnectionId + " on endpoint " + EndpointId + "; closing with 1013");
                            Volatile.Write(ref _Note, OverBudgetNote);
                            await CloseBothAsync(1013, "Try again later").ConfigureAwait(false);
                        }
                        while (!received.EndOfMessage)
                        {
                            received = await source.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                            if (received.MessageType == WebSocketMessageType.Close)
                            {
                                await ForwardCloseAsync(source, destination, destinationSend).ConfigureAwait(false);
                                return;
                            }
                        }
                        ShrinkBuffer(ref buffer, lease);
                        continue;
                    }

                    if (filled > _MaxMessageBytes)
                    {
                        // The rest of the message is read and discarded while the close handshake runs.
                        if (!closing)
                        {
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.TooLarge);
                            _Logging?.Warn(_Header + "WebSocket message over " + _MaxMessageBytes + " bytes (" + direction + ") for request " + ConnectionId + " on endpoint " + EndpointId + "; closing with 1009");
                            Volatile.Write(ref _Note, TooLargeNote);
                            await CloseBothAsync(1009, "Message too big").ConfigureAwait(false);
                        }
                        ShrinkBuffer(ref buffer, lease);
                        continue;
                    }

                    if (closing || interceptor == null)
                    {
                        ShrinkBuffer(ref buffer, lease);
                        continue;
                    }

                    WebSocketMessage message = new WebSocketMessage(messageDirection, received.MessageType, buffer.AsMemory(0, filled));
                    Activity? activity = HookTelemetry.Start(HookTelemetry.HookName.WebSocket, EndpointId);
                    long started = Stopwatch.GetTimestamp();
                    WebSocketVerdict? verdict = null;
                    string? failure = null;

                    hookCts ??= CancellationTokenSource.CreateLinkedTokenSource(token);
                    hookCts.CancelAfter(_HookTimeoutMs);
                    try
                    {
                        Task<WebSocketVerdict> call = fromClient
                            ? interceptor.OnClientMessageAsync(message, hookCts.Token)
                            : interceptor.OnOriginMessageAsync(message, hookCts.Token);
                        // WaitAsync enforces the timeout even when the interceptor ignores its token.
                        verdict = await call.WaitAsync(hookCts.Token).ConfigureAwait(false);
                        if (verdict == null) failure = HookTelemetry.Reason.InvalidVerdict;
                    }
                    catch (OperationCanceledException) when (hookCts.IsCancellationRequested)
                    {
                        failure = token.IsCancellationRequested ? HookTelemetry.Reason.Cancelled : HookTelemetry.Reason.Timeout;
                    }
                    catch (Exception e)
                    {
                        // D4: the request ID and the exception type only; the message may carry what the hook saw.
                        _Logging?.Warn(_Header + "WebSocket interceptor threw " + e.GetType().Name + " for request " + ConnectionId + " on endpoint " + EndpointId);
                        failure = HookTelemetry.Reason.Exception;
                    }

                    if (!hookCts.TryReset())
                    {
                        hookCts.Dispose();
                        hookCts = null;
                    }

                    double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;

                    if (failure != null)
                    {
                        // A call that is still running may read the payload, so its buffer is left to the GC.
                        returnBuffer = false;
                        if (failure == HookTelemetry.Reason.Cancelled)
                        {
                            HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Error, seconds, failure);
                            return;
                        }

                        bool timedOut = failure == HookTelemetry.Reason.Timeout;
                        if (timedOut)
                            _Logging?.Warn(_Header + "WebSocket interceptor did not finish within " + _HookTimeoutMs + " ms for request " + ConnectionId + " on endpoint " + EndpointId);
                        else if (failure == HookTelemetry.Reason.InvalidVerdict)
                            _Logging?.Warn(_Header + "WebSocket interceptor returned no verdict for request " + ConnectionId + " on endpoint " + EndpointId);
                        HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, timedOut ? HookTelemetry.Outcome.Timeout : HookTelemetry.Outcome.Error, seconds, failure);
                        WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.Error);
                        Volatile.Write(ref _Note, InterceptorFailedNote);
                        await CloseBothAsync(1011, "Internal error").ConfigureAwait(false);

                        buffer = ArrayPool<byte>.Shared.Rent(InitialBufferBytes);
                        returnBuffer = true;
                        lease?.TryResize(0);
                        continue;
                    }

                    switch (verdict!.Kind)
                    {
                        case WebSocketVerdictKindEnum.Forward:
                            HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Forward, seconds, null);
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.Forward);
                            await SendAsync(destination, destinationSend, buffer.AsMemory(0, filled), received.MessageType, token).ConfigureAwait(false);
                            break;
                        case WebSocketVerdictKindEnum.Replace:
                            HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Replace, seconds, null);
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.Replace);
                            await SendAsync(destination, destinationSend, verdict.Payload ?? Array.Empty<byte>(), verdict.MessageType, token).ConfigureAwait(false);
                            break;
                        case WebSocketVerdictKindEnum.Drop:
                            HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Drop, seconds, null);
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.Drop);
                            break;
                        case WebSocketVerdictKindEnum.Reply:
                            HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Reply, seconds, null);
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.Reply);
                            await SendAsync(source, sourceSend, verdict.Payload ?? Array.Empty<byte>(), verdict.MessageType, token).ConfigureAwait(false);
                            break;
                        default:
                            HookTelemetry.End(activity, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.Close, seconds, null);
                            WebSocketInterceptionTelemetry.RecordMessage(direction, WebSocketInterceptionTelemetry.Verdict.Close);
                            await CloseBothAsync(verdict.CloseCode, verdict.CloseReason).ConfigureAwait(false);
                            break;
                    }

                    ShrinkBuffer(ref buffer, lease);
                }
            }
            catch (Exception e) when (e is WebSocketException || e is IOException || e is OperationCanceledException || e is ObjectDisposedException || e is InvalidOperationException)
            {
                // The source ended without a close handshake, or the relay was aborted: tell the other side.
                await SendCloseAsync(destination, destinationSend, WebSocketCloseStatus.EndpointUnavailable, "Going away").ConfigureAwait(false);
            }
            finally
            {
                if (returnBuffer) ArrayPool<byte>.Shared.Return(buffer);
                hookCts?.Dispose();
            }
        }

        private static void ShrinkBuffer(ref byte[] buffer, HookBufferLease? lease)
        {
            if (buffer.Length <= InitialBufferBytes * 2) return;
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = ArrayPool<byte>.Shared.Rent(InitialBufferBytes);
            lease?.TryResize(0);
        }

        // The source sent a close frame: pass its code and reason on. When the destination already closed (it started the
        // close, or the relay did), its handshake is complete and nothing is sent.
        private async Task ForwardCloseAsync(WebSocket source, WebSocket destination, SemaphoreSlim destinationSend)
        {
            WebSocketCloseStatus status = source.CloseStatus ?? WebSocketCloseStatus.Empty;
            string? description = status == WebSocketCloseStatus.Empty ? null : source.CloseStatusDescription;
            await SendCloseAsync(destination, destinationSend, status, description).ConfigureAwait(false);
        }

        private async Task CloseBothAsync(int code, string? reason)
        {
            WebSocket? client;
            lock (_Lock)
            {
                if (_Closing != 0) return;
                _Closing = 1;
                _PendingCloseCode = code;
                _PendingCloseReason = reason;
                client = _Client;
            }

            // Before the sockets exist, RunAsync sends the close once it creates them.
            if (client == null) return;
            _ = AbortIfNotClosedAsync();
            await SendCloseToBothAsync(code, reason).ConfigureAwait(false);
        }

        private async Task SendCloseToBothAsync(int code, string? reason)
        {
            WebSocketCloseStatus status = (WebSocketCloseStatus)code;
            Task toClient = SendCloseAsync(_Client!, _ClientSend, status, reason);
            Task toOrigin = SendCloseAsync(_Origin!, _OriginSend, status, reason);
            await Task.WhenAll(toClient, toOrigin).ConfigureAwait(false);
        }

        private async Task AbortIfNotClosedAsync()
        {
            Task finished = await Task.WhenAny(_Completed.Task, Task.Delay(CloseHandshakeTimeout + CloseHandshakeTimeout)).ConfigureAwait(false);
            if (finished != _Completed.Task) Abort();
        }

        private async Task SendCloseAsync(WebSocket socket, SemaphoreSlim gate, WebSocketCloseStatus status, string? description)
        {
            if (!await gate.WaitAsync(CloseHandshakeTimeout).ConfigureAwait(false))
            {
                // A send is stuck on a peer that does not read; give up on this side.
                socket.Abort();
                return;
            }

            try
            {
                WebSocketState state = socket.State;
                if (state != WebSocketState.Open && state != WebSocketState.CloseReceived) return;
                using (CancellationTokenSource cts = new CancellationTokenSource(CloseHandshakeTimeout))
                    await socket.CloseOutputAsync(status, description, cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException || e is IOException || e is OperationCanceledException || e is ObjectDisposedException || e is InvalidOperationException || e is ArgumentException)
            {
                // The side is gone already.
            }
            finally
            {
                gate.Release();
            }
        }

        private static async Task SendAsync(WebSocket socket, SemaphoreSlim gate, ReadOnlyMemory<byte> payload, WebSocketMessageType type, CancellationToken token)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                WebSocketState state = socket.State;
                if (state != WebSocketState.Open && state != WebSocketState.CloseReceived) return;
                await socket.SendAsync(payload, type, true, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException || e is IOException || e is ObjectDisposedException || e is InvalidOperationException)
            {
                // The destination is gone; its own pump ends the connection.
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task IdleWatchAsync(CancellationToken token)
        {
            int interval = Math.Max(10, Math.Min(_IdleTimeoutMs / 4, 1000));
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(interval, token).ConfigureAwait(false);
                if (Environment.TickCount64 - Interlocked.Read(ref _LastActivity) >= _IdleTimeoutMs) return;
            }
        }

        // Abort both sockets. Cancelling the relay's token also ends reads pending on the connection streams, which
        // aborting a socket does not reach (the relay streams never dispose the streams they wrap).
        private void Abort()
        {
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Client?.Abort(); } catch (Exception) { }
            try { _Origin?.Abort(); } catch (Exception) { }
        }

        private async Task DisposeInterceptorAsync()
        {
            IWebSocketInterceptor? interceptor = _Interceptor;
            if (interceptor == null) return;
            try
            {
                if (interceptor is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else if (interceptor is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "WebSocket interceptor disposal threw " + e.GetType().Name + " for request " + ConnectionId + " on endpoint " + EndpointId);
            }
        }

        #endregion
    }
}
