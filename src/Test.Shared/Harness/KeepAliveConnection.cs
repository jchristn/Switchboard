#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One raw HTTP/1.1 client connection to 127.0.0.1 that sends requests one after another on the same socket, so a
    /// test can see whether the server keeps the connection alive, answers with <c>Connection: close</c>, or closes it.
    /// Responses must carry a <c>Content-Length</c> (chunked responses are not read).
    /// </summary>
    /// <remarks>Not thread safe: one request at a time.</remarks>
    public sealed class KeepAliveConnection : IDisposable
    {
        #region Private-Members

        private readonly TcpClient _Client;
        private readonly NetworkStream _Stream;
        private readonly int _Port;

        #endregion

        #region Constructors-and-Factories

        private KeepAliveConnection(TcpClient client, int port)
        {
            _Client = client;
            _Stream = client.GetStream();
            _Port = port;
        }

        /// <summary>
        /// Connect to a port on 127.0.0.1.
        /// </summary>
        /// <param name="port">Port.</param>
        /// <returns>The open connection.</returns>
        /// <exception cref="SocketException">Thrown when the connection is refused.</exception>
        public static async Task<KeepAliveConnection> OpenAsync(int port)
        {
            TcpClient client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
            client.NoDelay = true;
            return new KeepAliveConnection(client, port);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send a GET request without waiting for the response.
        /// </summary>
        /// <param name="path">Path beginning with '/'.</param>
        /// <returns>Task.</returns>
        public async Task SendGetAsync(string path)
        {
            byte[] request = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.1\r\nHost: 127.0.0.1:" + _Port + "\r\n\r\n");
            await _Stream.WriteAsync(request, 0, request.Length).ConfigureAwait(false);
            await _Stream.FlushAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Send a GET request and read its response.
        /// </summary>
        /// <param name="path">Path beginning with '/'.</param>
        /// <returns>Response.</returns>
        /// <exception cref="IOException">Thrown when the connection closes before the response is complete.</exception>
        public async Task<KeepAliveResponse> GetAsync(string path)
        {
            await SendGetAsync(path).ConfigureAwait(false);
            return await ReadResponseAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Read the next response (up to 20 seconds).
        /// </summary>
        /// <returns>Response.</returns>
        /// <exception cref="IOException">Thrown when the connection closes before the response is complete.</exception>
        /// <exception cref="InvalidDataException">Thrown for a chunked response.</exception>
        public async Task<KeepAliveResponse> ReadResponseAsync()
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                string head = await ReadHeadAsync(cts.Token).ConfigureAwait(false);
                string[] lines = head.Split("\r\n");
                KeepAliveResponse response = new KeepAliveResponse();
                string[] statusParts = lines[0].Split(' ');
                if (statusParts.Length > 1) response.Status = Int32.Parse(statusParts[1]);
                long contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon < 1) continue;
                    string name = lines[i].Substring(0, colon).Trim();
                    string value = lines[i].Substring(colon + 1).Trim();
                    if (name.Equals("Connection", StringComparison.OrdinalIgnoreCase)) response.Connection = value.ToLowerInvariant();
                    else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) contentLength = Int64.Parse(value);
                    else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("chunked responses are not read");
                }

                byte[] body = new byte[contentLength];
                int read = 0;
                while (read < body.Length)
                {
                    int n = await _Stream.ReadAsync(body, read, body.Length - read, cts.Token).ConfigureAwait(false);
                    if (n == 0) throw new IOException("connection closed inside the body");
                    read += n;
                }
                response.Body = Encoding.UTF8.GetString(body);
                return response;
            }
        }

        /// <summary>
        /// Wait until the server closes the connection.
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <returns>True when the server closed (or reset) the connection; false on timeout.</returns>
        public async Task<bool> WaitForCloseAsync(TimeSpan timeout)
        {
            byte[] buffer = new byte[256];
            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                try
                {
                    while (true)
                    {
                        int n = await _Stream.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                        if (n == 0) return true;
                    }
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch (IOException)
                {
                    return true;
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Stream.Dispose();
            _Client.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<string> ReadHeadAsync(CancellationToken token)
        {
            List<byte> bytes = new List<byte>();
            byte[] one = new byte[1];
            while (true)
            {
                int n = await _Stream.ReadAsync(one, 0, 1, token).ConfigureAwait(false);
                if (n == 0) throw new IOException("connection closed before the response headers");
                bytes.Add(one[0]);
                int c = bytes.Count;
                if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n')
                    return Encoding.ASCII.GetString(bytes.ToArray(), 0, c - 4);
            }
        }

        #endregion
    }
}
