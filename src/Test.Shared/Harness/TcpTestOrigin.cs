namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A raw TCP origin for the TCP proxy tests. Listens on a loopback address and runs a handler per connection (echo
    /// by default). Counts connections and keeps the first bytes each connection sent (for the PROXY protocol tests).
    /// Thread-safe.
    /// </summary>
    public sealed class TcpTestOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port the origin listens on.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Address the origin listens on.
        /// </summary>
        public IPAddress Address { get; }

        /// <summary>
        /// Connections accepted so far.
        /// </summary>
        public int Accepted => Volatile.Read(ref _Accepted);

        /// <summary>
        /// Connections open now.
        /// </summary>
        public int Open => Volatile.Read(ref _Open);

        /// <summary>
        /// The handler run for each connection. Default is <see cref="EchoAsync"/>.
        /// </summary>
        public Func<Socket, CancellationToken, Task> Handler { get; set; } = EchoAsync;

        /// <summary>
        /// Headers captured by <see cref="CaptureProxyHeaderThenEchoAsync"/>, in connection order.
        /// </summary>
        public ConcurrentQueue<byte[]> CapturedHeaders { get; } = new ConcurrentQueue<byte[]>();

        #endregion

        #region Private-Members

        private readonly Socket _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly List<Socket> _Clients = new List<Socket>();
        private readonly object _Lock = new object();
        private int _Accepted = 0;
        private int _Open = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start listening on a free port.
        /// </summary>
        /// <param name="address">Loopback address; null uses 127.0.0.1.</param>
        public TcpTestOrigin(IPAddress? address = null)
        {
            Address = address ?? IPAddress.Loopback;
            Port = TestPorts.Next();
            _Listener = new Socket(Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            _Listener.Bind(new IPEndPoint(Address, Port));
            _Listener.Listen(2048);
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Echo every byte back; on end of stream, end the reply stream and close.
        /// </summary>
        /// <param name="socket">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task EchoAsync(Socket socket, CancellationToken token)
        {
            byte[] buffer = new byte[65536];
            while (true)
            {
                int read = await socket.ReceiveAsync(buffer, SocketFlags.None, token).ConfigureAwait(false);
                if (read == 0) break;
                int sent = 0;
                while (sent < read) sent += await socket.SendAsync(new ArraySegment<byte>(buffer, sent, read - sent), SocketFlags.None, token).ConfigureAwait(false);
            }
            socket.Shutdown(SocketShutdown.Send);
        }

        /// <summary>
        /// Read a PROXY protocol v2 header (16 bytes plus its length), keep it in <see cref="CapturedHeaders"/>, then echo.
        /// A connection whose first bytes are not the v2 signature has those bytes captured (up to 16) and echoed.
        /// </summary>
        /// <param name="socket">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CaptureProxyHeaderThenEchoAsync(Socket socket, CancellationToken token)
        {
            byte[] fixedPart = new byte[16];
            int got = await ReadAtMostAsync(socket, fixedPart, 16, token).ConfigureAwait(false);
            bool isHeader = got == 16 && fixedPart[0] == 0x0D && fixedPart[1] == 0x0A && fixedPart[11] == 0x0A;
            if (!isHeader)
            {
                byte[] first = new byte[got];
                Array.Copy(fixedPart, first, got);
                CapturedHeaders.Enqueue(first);
                if (got > 0) await socket.SendAsync(new ArraySegment<byte>(fixedPart, 0, got), SocketFlags.None, token).ConfigureAwait(false);
                if (got < 16) { socket.Shutdown(SocketShutdown.Send); return; }
                await EchoAsync(socket, token).ConfigureAwait(false);
                return;
            }

            int length = (fixedPart[14] << 8) | fixedPart[15];
            byte[] header = new byte[16 + length];
            Array.Copy(fixedPart, header, 16);
            byte[] rest = new byte[length];
            await ReadAtMostAsync(socket, rest, length, token).ConfigureAwait(false);
            Array.Copy(rest, 0, header, 16, length);
            CapturedHeaders.Enqueue(header);
            await EchoAsync(socket, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read until <paramref name="count"/> bytes arrived or the stream ended.
        /// </summary>
        /// <param name="socket">Socket.</param>
        /// <param name="buffer">Buffer.</param>
        /// <param name="count">Bytes wanted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes read.</returns>
        public static async Task<int> ReadAtMostAsync(Socket socket, byte[] buffer, int count, CancellationToken token)
        {
            int total = 0;
            while (total < count)
            {
                int read = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, total, count - total), SocketFlags.None, token).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }
            return total;
        }

        /// <summary>
        /// Stop listening and close every connection.
        /// </summary>
        public void Dispose()
        {
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Listener.Close(); } catch (SocketException) { }
            lock (_Lock)
            {
                foreach (Socket s in _Clients)
                {
                    try { s.Close(); } catch (SocketException) { } catch (ObjectDisposedException) { }
                }
                _Clients.Clear();
            }
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync()
        {
            while (!_Cts.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await _Listener.AcceptAsync(_Cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    if (_Cts.IsCancellationRequested) return;
                    continue;
                }

                Interlocked.Increment(ref _Accepted);
                Interlocked.Increment(ref _Open);
                lock (_Lock) _Clients.Add(client);
                Func<Socket, CancellationToken, Task> handler = Handler;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await handler(client, _Cts.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _Open);
                        lock (_Lock) _Clients.Remove(client);
                        try { client.Close(); } catch (SocketException) { } catch (ObjectDisposedException) { }
                    }
                });
            }
        }

        #endregion
    }
}
