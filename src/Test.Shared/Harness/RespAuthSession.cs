#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// One connection of <see cref="RespAuthHandler"/>. A client loop reads commands: before authentication it answers
    /// <c>AUTH</c> (<c>+OK</c> or <c>-WRONGPASS</c>), <c>QUIT</c>, and <c>-NOAUTH</c> for anything else; afterwards it
    /// sends each command on to the origin, tracking subscribed channels. An origin loop writes the origin's replies and
    /// pushed messages back. When the origin ends or fails, the session dials again (with retries), subscribes again,
    /// and swallows the confirmations of that subscribe. Commands in flight when an origin is lost are lost.
    /// </summary>
    public sealed class RespAuthSession : ITcpSessionHandler
    {
        #region Private-Members

        private readonly RespAuthHandler _Factory;
        private readonly SemaphoreSlim _OriginGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _ClientWrite = new SemaphoreSlim(1, 1);
        private readonly HashSet<string> _Channels = new HashSet<string>(StringComparer.Ordinal);
        private TcpOriginConnection? _Origin = null;
        private int _Swallow = 0;

        #endregion

        #region Constructors-and-Factories

        internal RespAuthSession(RespAuthHandler factory)
        {
            _Factory = factory;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Serve the connection.
        /// </summary>
        /// <param name="context">Connection.</param>
        /// <param name="token">Cancelled when the proxy closes the connection.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(TcpSessionContext context, CancellationToken token)
        {
            RespReader client = new RespReader(context.ClientStream);
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task? originLoop = null;
                try
                {
                    bool authenticated = false;
                    while (true)
                    {
                        RespFrame? frame = await client.ReadFrameAsync(stop.Token).ConfigureAwait(false);
                        if (frame == null) return;
                        string command = (frame.Items != null && frame.Items.Count > 0 ? frame.Items[0] : null)?.ToUpperInvariant() ?? "";

                        if (!authenticated)
                        {
                            if (command == "AUTH" && frame.Items!.Count >= 2)
                            {
                                if (String.Equals(frame.Items[frame.Items.Count - 1], _Factory.Password, StringComparison.Ordinal))
                                {
                                    authenticated = true;
                                    context.State = "authenticated";
                                    await DialAsync(context, false, stop.Token).ConfigureAwait(false);
                                    originLoop = OriginLoopAsync(context, stop.Token);
                                    await WriteClientAsync(context, "+OK\r\n", stop.Token).ConfigureAwait(false);
                                }
                                else
                                {
                                    await WriteClientAsync(context, "-WRONGPASS invalid username-password pair or user is disabled.\r\n", stop.Token).ConfigureAwait(false);
                                }
                            }
                            else if (command == "QUIT")
                            {
                                await WriteClientAsync(context, "+OK\r\n", stop.Token).ConfigureAwait(false);
                                return;
                            }
                            else
                            {
                                await WriteClientAsync(context, "-NOAUTH Authentication required.\r\n", stop.Token).ConfigureAwait(false);
                            }
                            continue;
                        }

                        if (command == "QUIT")
                        {
                            await WriteClientAsync(context, "+OK\r\n", stop.Token).ConfigureAwait(false);
                            return;
                        }
                        if (command == "AUTH")
                        {
                            await WriteClientAsync(context, "+OK\r\n", stop.Token).ConfigureAwait(false);
                            continue;
                        }

                        lock (_Channels)
                        {
                            if (command == "SUBSCRIBE") foreach (string? ch in frame.Items!.Skip(1)) if (ch != null) _Channels.Add(ch);
                            if (command == "UNSUBSCRIBE") foreach (string? ch in frame.Items!.Skip(1)) if (ch != null) _Channels.Remove(ch);
                        }
                        await SendToOriginAsync(context, frame.Raw, stop.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    try { stop.Cancel(); } catch (ObjectDisposedException) { }
                    if (originLoop != null)
                    {
                        try { await originLoop.ConfigureAwait(false); } catch (Exception) { }
                    }
                    TcpOriginConnection? origin = _Origin;
                    if (origin != null) await origin.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods

        private async Task SendToOriginAsync(TcpSessionContext context, byte[] data, CancellationToken token)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                TcpOriginConnection? origin = _Origin;
                if (origin == null) return;
                try
                {
                    await origin.Stream.WriteAsync(data, token).ConfigureAwait(false);
                    return;
                }
                catch (IOException)
                {
                    await ReconnectAsync(context, origin, token).ConfigureAwait(false);
                }
            }
        }

        // Write the origin's replies and pushes to the client; dial again when the origin is lost.
        private async Task OriginLoopAsync(TcpSessionContext context, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpOriginConnection? origin = _Origin;
                if (origin == null) return;
                RespReader reader = new RespReader(origin.Stream);
                try
                {
                    while (true)
                    {
                        RespFrame? frame = await reader.ReadFrameAsync(token).ConfigureAwait(false);
                        if (frame == null) break;
                        if (frame.Type == '*' && frame.Items != null && frame.Items.Count == 3
                            && String.Equals(frame.Items[0], "subscribe", StringComparison.Ordinal)
                            && Interlocked.CompareExchange(ref _Swallow, 0, 0) > 0)
                        {
                            Interlocked.Decrement(ref _Swallow);
                            continue;
                        }
                        await WriteClientAsync(context, frame.Raw, token).ConfigureAwait(false);
                    }
                }
                catch (IOException)
                {
                }
                catch (InvalidDataException)
                {
                }
                catch (ObjectDisposedException)
                {
                }

                if (token.IsCancellationRequested) return;
                await ReconnectAsync(context, origin, token).ConfigureAwait(false);
            }
        }

        private async Task ReconnectAsync(TcpSessionContext context, TcpOriginConnection lost, CancellationToken token)
        {
            await _OriginGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(_Origin, lost)) return;
                await lost.DisposeAsync().ConfigureAwait(false);
                await DialAsync(context, true, token).ConfigureAwait(false);
                List<string> channels;
                lock (_Channels) channels = _Channels.ToList();
                if (channels.Count > 0)
                {
                    Interlocked.Exchange(ref _Swallow, channels.Count);
                    List<string> parts = new List<string> { "SUBSCRIBE" };
                    parts.AddRange(channels);
                    await _Origin!.Stream.WriteAsync(RespReader.Command(parts.ToArray()), token).ConfigureAwait(false);
                    _Factory.NoteResubscribe();
                }
            }
            finally
            {
                _OriginGate.Release();
            }
        }

        // Dial with retries: an origin that just stopped may still be chosen until its health check fails.
        private async Task DialAsync(TcpSessionContext context, bool reconnect, CancellationToken token)
        {
            TcpOriginDialException? last = null;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    TcpOriginConnection origin = await context.DialOriginAsync(token).ConfigureAwait(false);
                    _Origin = origin;
                    _Factory.NoteDial(origin.OriginId, reconnect);
                    return;
                }
                catch (TcpOriginDialException e)
                {
                    last = e;
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }
            throw last!;
        }

        private Task WriteClientAsync(TcpSessionContext context, string text, CancellationToken token)
        {
            return WriteClientAsync(context, Encoding.UTF8.GetBytes(text), token);
        }

        private async Task WriteClientAsync(TcpSessionContext context, byte[] data, CancellationToken token)
        {
            await _ClientWrite.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await context.ClientStream.WriteAsync(data, token).ConfigureAwait(false);
            }
            finally
            {
                _ClientWrite.Release();
            }
        }

        #endregion
    }
}
