#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Buffers;
    using System.IO;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Runtime.ExceptionServices;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The byte relay of the TCP proxy, for session handlers (v7.1, E8) that hand a connection back to a plain relay after
    /// a handshake, and for the proxy itself. Bytes are copied both ways with pooled buffers until both sides end their
    /// streams, or either side fails. Stateless and thread-safe; each call relays one pair of streams.
    /// </summary>
    public static class TcpRelay
    {
        #region Public-Members

        /// <summary>
        /// Size of each pooled relay buffer, in bytes, one per direction. Value is 65536.
        /// </summary>
        public const int BufferSize = 65536;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Relay bytes between a client stream and an origin stream until both ends finish, with the semantics of the
        /// proxy's own relay. When one side ends its stream (a read returns 0), the end is passed on to the other side
        /// and the opposite direction keeps flowing until it ends too: <see cref="TcpSessionContext.ClientStream"/>,
        /// <see cref="TcpOriginConnection.Stream"/>, and <see cref="System.Net.Sockets.NetworkStream"/> send a FIN,
        /// <see cref="SslStream"/> sends its TLS close notification, and any other stream cannot pass the end on, so its
        /// direction simply stops. When either side fails (a reset or another read or write error), both streams are
        /// reset at once: the session streams and network streams close their sockets with a reset, and any other
        /// stream is disposed. Neither stream is disposed when the relay ends normally. Buffered bytes are not held back:
        /// each read is written on before the next read.
        /// </summary>
        /// <param name="client">The client's stream, usually <see cref="TcpSessionContext.ClientStream"/>. Cannot be null.</param>
        /// <param name="origin">The origin's stream, usually <see cref="TcpOriginConnection.Stream"/>. Cannot be null.</param>
        /// <param name="token">Stops the relay; both directions end and <see cref="OperationCanceledException"/> is thrown.
        /// The session's own token is cancelled when the connection must close (idle, lifetime, drain deadline,
        /// shutdown).</param>
        /// <returns>How the relay ended: <see cref="TcpCloseReasonEnum.ClientFin"/> or
        /// <see cref="TcpCloseReasonEnum.OriginFin"/> (both sides ended their streams; the side that ended first), or
        /// <see cref="TcpCloseReasonEnum.ClientRst"/> or <see cref="TcpCloseReasonEnum.OriginRst"/> (the side that failed
        /// first). Inside a session handler, the first value returned also becomes the session's close reason when the
        /// handler then returns normally.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="client"/> or <paramref name="origin"/> is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        /// <exception cref="IOException">Thrown when both directions stopped because a stream was closed elsewhere.</exception>
        /// <exception cref="Exception">Any other exception a stream's read, write, or end-of-stream call throws (for example
        /// an <see cref="InvalidOperationException"/> from a custom stream) is rethrown with its own type and stack, after
        /// both streams were reset as for a failure and both directions stopped, so no pooled buffer or direction is left
        /// running. The side whose stream threw is recorded as <see cref="TcpCloseReasonEnum.ClientRst"/> or
        /// <see cref="TcpCloseReasonEnum.OriginRst"/>.</exception>
        public static async Task<TcpCloseReasonEnum> PumpAsync(Stream client, Stream origin, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(origin);
            token.ThrowIfCancellationRequested();

            TcpPumpState state = new TcpPumpState();
            TcpCloseReasonEnum? observed = await RunAsync(client, origin, state, token).ConfigureAwait(false);
            Exception? fault = state.Fault;
            if (fault != null && observed.HasValue)
            {
                if (client is TcpSocketStream faultedSession) faultedSession.Connection.NoteObserved(observed.Value);
                else if (origin is TcpSocketStream faultedOrigin) faultedOrigin.Connection.NoteObserved(observed.Value);
                ExceptionDispatchInfo.Capture(fault).Throw();
            }
            if (!observed.HasValue)
            {
                token.ThrowIfCancellationRequested();
                throw new IOException("The relay stopped because a stream was closed while it ran.");
            }

            if (client is TcpSocketStream session) session.Connection.NoteObserved(observed.Value);
            else if (origin is TcpSocketStream originSession) originSession.Connection.NoteObserved(observed.Value);
            return observed.Value;
        }

        #endregion

        #region Internal-Methods

        // Relay both directions. Returns the side that ended first (both ended) or failed first, or null when the relay was
        // stopped (the token, or streams closed elsewhere). A failure resets both streams before the other direction stops.
        // Never throws for a stream failure: any exception a stream throws ends its direction as a reset of that side (kept
        // in the state's Fault), and both directions are always awaited, so their pooled buffers are returned.
        internal static Task<TcpCloseReasonEnum?> RunAsync(Stream client, Stream origin, CancellationToken token)
        {
            return RunAsync(client, origin, new TcpPumpState(), token);
        }

        internal static async Task<TcpCloseReasonEnum?> RunAsync(Stream client, Stream origin, TcpPumpState state, CancellationToken token)
        {
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task<TcpPumpResultEnum> up = PumpOneAsync(client, origin, state, true, stop.Token);
                Task<TcpPumpResultEnum> down = PumpOneAsync(origin, client, state, false, stop.Token);

                // When one direction fails, the other is stopped at once (a reset closes the whole connection).
                Task<TcpPumpResultEnum> first = await Task.WhenAny(up, down).ConfigureAwait(false);
                bool upFirst = first == up;
                TcpCloseReasonEnum? observed = Classify(upFirst, ResultOf(first));
                if (observed.HasValue)
                {
                    try { stop.Cancel(); } catch (AggregateException) { }
                    Abort(client);
                    Abort(origin);
                }

                try
                {
                    await Task.WhenAll(up, down).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // PumpOneAsync does not fault; ResultOf below treats a faulted direction as a reset regardless.
                }
                TcpPumpResultEnum[] results = new TcpPumpResultEnum[] { ResultOf(up), ResultOf(down) };
                if (!observed.HasValue)
                {
                    // The first direction ended normally; the second may still have failed.
                    observed = Classify(!upFirst, upFirst ? results[1] : results[0]);
                    if (observed.HasValue)
                    {
                        Abort(client);
                        Abort(origin);
                    }
                    else if (results[0] == TcpPumpResultEnum.SourceEnded && results[1] == TcpPumpResultEnum.SourceEnded)
                    {
                        observed = state.ClientFinFirst ? TcpCloseReasonEnum.ClientFin : TcpCloseReasonEnum.OriginFin;
                    }
                }
                return observed;
            }
        }

        // A failed direction names the side that failed: reading from the client or writing to the client is the client;
        // the origin likewise. Null when the direction ended normally or was stopped.
        internal static TcpCloseReasonEnum? Classify(bool clientToOrigin, TcpPumpResultEnum result)
        {
            switch (result)
            {
                case TcpPumpResultEnum.SourceReset:
                    return clientToOrigin ? TcpCloseReasonEnum.ClientRst : TcpCloseReasonEnum.OriginRst;
                case TcpPumpResultEnum.DestinationReset:
                    return clientToOrigin ? TcpCloseReasonEnum.OriginRst : TcpCloseReasonEnum.ClientRst;
                default:
                    return null;
            }
        }

        #endregion

        #region Private-Methods

        // The result of a finished direction; one that faulted (which PumpOneAsync does not) counts as a reset of its source.
        private static TcpPumpResultEnum ResultOf(Task<TcpPumpResultEnum> direction)
        {
            return direction.IsCompletedSuccessfully ? direction.Result : TcpPumpResultEnum.SourceReset;
        }

        // Relay one direction. SourceEnded when the source ended its stream normally (the end is passed on); SourceReset or
        // DestinationReset on a reset or error of that side; Cancelled when stopped or a stream was closed. Any other exception
        // (a stream that throws something unexpected) is a reset of the side that threw, kept as the state's Fault.
        private static async Task<TcpPumpResultEnum> PumpOneAsync(Stream source, Stream destination, TcpPumpState state, bool clientToOrigin, CancellationToken token)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            bool reading = true;
            try
            {
                while (true)
                {
                    int read;
                    reading = true;
                    try
                    {
                        read = await source.ReadAsync(new Memory<byte>(buffer, 0, BufferSize), token).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        return token.IsCancellationRequested ? TcpPumpResultEnum.Cancelled : TcpPumpResultEnum.SourceReset;
                    }
                    catch (SocketException)
                    {
                        return token.IsCancellationRequested ? TcpPumpResultEnum.Cancelled : TcpPumpResultEnum.SourceReset;
                    }

                    reading = false;
                    if (read == 0)
                    {
                        state.NoteFin(clientToOrigin);
                        await ShutdownSendAsync(destination).ConfigureAwait(false);
                        return TcpPumpResultEnum.SourceEnded;
                    }

                    try
                    {
                        await destination.WriteAsync(new ReadOnlyMemory<byte>(buffer, 0, read), token).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        return token.IsCancellationRequested ? TcpPumpResultEnum.Cancelled : TcpPumpResultEnum.DestinationReset;
                    }
                    catch (SocketException)
                    {
                        return token.IsCancellationRequested ? TcpPumpResultEnum.Cancelled : TcpPumpResultEnum.DestinationReset;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                return TcpPumpResultEnum.Cancelled;
            }
            catch (OperationCanceledException)
            {
                return TcpPumpResultEnum.Cancelled;
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested) return TcpPumpResultEnum.Cancelled;
                state.NoteFault(e);
                return reading ? TcpPumpResultEnum.SourceReset : TcpPumpResultEnum.DestinationReset;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        // Pass a side's end on: a FIN for socket streams, the TLS close notification for SslStream, nothing otherwise.
        private static async Task ShutdownSendAsync(Stream destination)
        {
            try
            {
                if (destination is TcpSocketStream session)
                {
                    session.ShutdownSend();
                }
                else if (destination is NetworkStream network)
                {
                    network.Socket.Shutdown(SocketShutdown.Send);
                }
                else if (destination is SslStream ssl)
                {
                    await ssl.ShutdownAsync().ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        // Reset a side: close a socket stream's socket with a reset, dispose any other stream.
        private static void Abort(Stream stream)
        {
            try
            {
                if (stream is TcpSocketStream session) session.Abort();
                else if (stream is NetworkStream network) TcpProxyConnection.CloseSocket(network.Socket, true);
                else stream.Dispose();
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (NotSupportedException)
            {
            }
        }

        #endregion
    }
}
