namespace SampleGateway
{
    using System;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The sample's built-in TCP origin: echoes every byte back on each connection until the client closes. It never
    /// sees the password line; the gateway's handler consumes it. Thread safe.
    /// </summary>
    public sealed class DemoTcpEchoOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Connections accepted so far (health checks included).
        /// </summary>
        public int Connections => Volatile.Read(ref _Connections);

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private int _Connections = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate (not started).
        /// </summary>
        /// <param name="port">Port to bind on 127.0.0.1, 1 to 65535.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="port"/> is out of range.</exception>
        public DemoTcpEchoOrigin(int port)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            Port = port;
            _Listener = new TcpListener(IPAddress.Loopback, port);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start listening.
        /// </summary>
        public void Start()
        {
            _Listener.Start();
            _ = Task.Run(() => AcceptLoopAsync(_Stop.Token));
        }

        /// <summary>
        /// Stop listening and close every connection.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Stop.Cancel();
            _Listener.Stop();
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _Listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (SocketException)
                {
                    continue;
                }

                Interlocked.Increment(ref _Connections);
                _ = Task.Run(() => EchoAsync(client, token));
            }
        }

        private static async Task EchoAsync(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[8192];
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                        if (read == 0) return;
                        await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    // A reset, or the origin stopping: the connection is over either way.
                }
            }
        }

        #endregion
    }
}
