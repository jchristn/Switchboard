#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP/1.1 origin over TLS that answers every request (GET without a body, keep-alive) with
    /// <c>sni=NAME;host=HOST</c>: the server name the client sent in the TLS handshake (empty when none) and the
    /// request's <c>Host</c> header. Binds 127.0.0.1. Thread-safe.
    /// </summary>
    public sealed class SniEchoOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Requests answered, health checks included.
        /// </summary>
        public int Requests
        {
            get => Volatile.Read(ref _Requests);
        }

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly X509Certificate2 _Certificate;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private int _Requests = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free test port.
        /// </summary>
        /// <param name="certificate">Server certificate, with its private key.</param>
        public SniEchoOrigin(X509Certificate2 certificate)
        {
            _Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
            Port = TestPorts.Next();
            _Listener = new TcpListener(IPAddress.Loopback, Port);
            _Listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Dispose()
        {
            _Cts.Cancel();
            try { _Listener.Stop(); } catch (Exception) { }
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync()
        {
            while (!_Cts.IsCancellationRequested)
            {
                TcpClient tcp;
                try
                {
                    tcp = await _Listener.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                _ = Task.Run(() => ServeAsync(tcp));
            }
        }

        private async Task ServeAsync(TcpClient tcp)
        {
            using (tcp)
            using (SslStream ssl = new SslStream(tcp.GetStream(), false))
            {
                try
                {
                    string sni = "";
                    CancellationToken token = _Cts.Token;
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificateSelectionCallback = (sender, name) =>
                        {
                            sni = name ?? "";
                            return _Certificate;
                        },
                        ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 }
                    }, token).ConfigureAwait(false);

                    byte[] buffer = new byte[8192];
                    StringBuilder pending = new StringBuilder();
                    while (!token.IsCancellationRequested)
                    {
                        int read = await ssl.ReadAsync(buffer, token).ConfigureAwait(false);
                        if (read <= 0) return;
                        pending.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        int end;
                        while ((end = pending.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0)
                        {
                            string head = pending.ToString(0, end);
                            pending.Remove(0, end + 4);
                            Interlocked.Increment(ref _Requests);
                            string host = "";
                            foreach (string line in head.Split("\r\n"))
                            {
                                if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = line.Substring(5).Trim();
                            }
                            byte[] body = Encoding.UTF8.GetBytes("sni=" + sni + ";host=" + host);
                            string response = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length + "\r\n\r\n";
                            await ssl.WriteAsync(Encoding.ASCII.GetBytes(response), token).ConfigureAwait(false);
                            await ssl.WriteAsync(body, token).ConfigureAwait(false);
                            await ssl.FlushAsync(token).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception)
                {
                    // The client went away or the handshake failed.
                }
            }
        }

        #endregion
    }
}
