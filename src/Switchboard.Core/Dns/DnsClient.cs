#nullable enable

namespace Switchboard.Core.Dns
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A minimal DNS stub resolver: sends one question to the configured servers in order, over UDP, and asks again over
    /// TCP when the UDP answer is truncated (TC bit). A server that times out, cannot be reached, answers with a different
    /// ID or question, or answers with an error other than "no such name" is skipped for the next one. No caching, no
    /// EDNS, no DNSSEC. Thread-safe: each query uses its own sockets.
    /// </summary>
    public class DnsClient
    {
        #region Public-Members

        /// <summary>
        /// The servers asked, in order. Never null or empty.
        /// </summary>
        public IReadOnlyList<IPEndPoint> Servers
        {
            get => _Servers;
        }

        /// <summary>
        /// Time allowed for each server (UDP and, when needed, TCP together), in milliseconds. Default is 2000. Minimum is
        /// 100. Maximum is 30,000. Values are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 100, 30000);
        }

        /// <summary>
        /// Largest UDP answer accepted, in bytes. Default is 4096 (a server without EDNS sends at most 512 and sets the TC
        /// bit beyond that). Minimum is 512. Maximum is 65,535. Values are clamped.
        /// </summary>
        public int UdpBufferBytes
        {
            get => _UdpBufferBytes;
            set => _UdpBufferBytes = Math.Clamp(value, 512, 65535);
        }

        #endregion

        #region Private-Members

        private readonly IReadOnlyList<IPEndPoint> _Servers;
        private int _TimeoutMs = 2000;
        private int _UdpBufferBytes = 4096;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="servers">Servers to ask, in order. Cannot be null or empty.</param>
        /// <exception cref="ArgumentNullException">Thrown when servers is null.</exception>
        /// <exception cref="ArgumentException">Thrown when servers is empty or holds a null entry.</exception>
        public DnsClient(IEnumerable<IPEndPoint> servers)
        {
            ArgumentNullException.ThrowIfNull(servers);
            List<IPEndPoint> list = new List<IPEndPoint>(servers);
            if (list.Count == 0) throw new ArgumentException("At least one DNS server is required.", nameof(servers));
            if (list.Exists(s => s == null)) throw new ArgumentException("A DNS server entry is null.", nameof(servers));
            _Servers = list;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Ask the servers one question and return the first usable answer. An answer with "no such name" (NXDOMAIN) is
        /// usable: it is returned with no records.
        /// </summary>
        /// <param name="name">Name. Cannot be null or empty.</param>
        /// <param name="type">Record type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when name is null or empty.</exception>
        /// <exception cref="DnsFormatException">Thrown when the name cannot be encoded.</exception>
        /// <exception cref="DnsQueryException">Thrown when no server gave a usable answer.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<DnsResponse> QueryAsync(string name, DnsRecordTypeEnum type, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            string question = name.TrimEnd('.');
            string? lastError = null;
            Exception? lastException = null;

            foreach (IPEndPoint server in _Servers)
            {
                token.ThrowIfCancellationRequested();
                ushort id = (ushort)RandomNumberGenerator.GetInt32(0, 65536);
                byte[] query = DnsMessageCodec.BuildQuery(id, question, type);

                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(_TimeoutMs);
                    try
                    {
                        DnsResponse response = await QueryUdpAsync(server, query, id, question, type, timeout.Token).ConfigureAwait(false);
                        if (response.Truncated)
                            response = await QueryTcpAsync(server, query, id, question, type, timeout.Token).ConfigureAwait(false);

                        if (response.ResponseCode == 0 || response.ResponseCode == 3) return response;
                        lastError = server + " answered with response code " + response.ResponseCode;
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        lastError = server + " did not answer within " + _TimeoutMs + "ms";
                    }
                    catch (Exception e) when (e is SocketException || e is DnsFormatException || e is System.IO.IOException)
                    {
                        lastError = server + ": " + e.Message;
                        lastException = e;
                    }
                }
            }

            string message = "No DNS server answered " + type + " " + question + (lastError != null ? "; last: " + lastError : "");
            throw lastException != null ? new DnsQueryException(message, lastException) : new DnsQueryException(message);
        }

        #endregion

        #region Private-Methods

        private async Task<DnsResponse> QueryUdpAsync(IPEndPoint server, byte[] query, ushort id, string question, DnsRecordTypeEnum type, CancellationToken token)
        {
            using (Socket socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
            {
                await socket.ConnectAsync(server, token).ConfigureAwait(false);
                await socket.SendAsync(query, SocketFlags.None, token).ConfigureAwait(false);
                byte[] buffer = new byte[_UdpBufferBytes];

                while (true)
                {
                    int received = await socket.ReceiveAsync(buffer, SocketFlags.None, token).ConfigureAwait(false);
                    DnsResponse response;
                    try
                    {
                        response = DnsMessageCodec.Parse(buffer, received);
                    }
                    catch (DnsFormatException)
                    {
                        // A stray or damaged datagram: keep waiting for the answer until the timeout.
                        continue;
                    }

                    // A datagram for another query (a late answer, or spoofing) is ignored.
                    if (Matches(response, id, question, type)) return response;
                }
            }
        }

        private static async Task<DnsResponse> QueryTcpAsync(IPEndPoint server, byte[] query, ushort id, string question, DnsRecordTypeEnum type, CancellationToken token)
        {
            using (Socket socket = new Socket(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.NoDelay = true;
                await socket.ConnectAsync(server, token).ConfigureAwait(false);
                byte[] framed = new byte[query.Length + 2];
                BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
                Buffer.BlockCopy(query, 0, framed, 2, query.Length);
                await socket.SendAsync(framed, SocketFlags.None, token).ConfigureAwait(false);

                byte[] lengthBytes = new byte[2];
                await ReceiveExactlyAsync(socket, lengthBytes, token).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);
                byte[] message = new byte[length];
                await ReceiveExactlyAsync(socket, message, token).ConfigureAwait(false);

                DnsResponse response = DnsMessageCodec.Parse(message);
                if (!Matches(response, id, question, type))
                    throw new DnsFormatException("The TCP answer does not match the question.");
                return response;
            }
        }

        private static async Task ReceiveExactlyAsync(Socket socket, byte[] buffer, CancellationToken token)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int n = await socket.ReceiveAsync(new Memory<byte>(buffer, read, buffer.Length - read), SocketFlags.None, token).ConfigureAwait(false);
                if (n <= 0) throw new System.IO.IOException("The DNS server closed the TCP connection after " + read + " of " + buffer.Length + " bytes.");
                read += n;
            }
        }

        private static bool Matches(DnsResponse response, ushort id, string question, DnsRecordTypeEnum type)
        {
            if (!response.IsResponse || response.Id != id) return false;
            if (response.QuestionName == null) return true;
            return String.Equals(response.QuestionName, question, StringComparison.OrdinalIgnoreCase) && response.QuestionType == (ushort)type;
        }

        #endregion
    }
}
