#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Buffers.Binary;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Sends DNS messages to one server: UDP first, and TCP when the answer is truncated (or for a message too large for
    /// UDP). Answers whose ID does not match are ignored. Thread safe: every exchange uses its own socket.
    /// </summary>
    internal sealed class DnsClient
    {
        #region Public-Members

        /// <summary>
        /// Timeout of each attempt, in milliseconds.
        /// </summary>
        public int TimeoutMs { get; }

        #endregion

        #region Private-Members

        private const int _MaxUdpRequest = 512;
        private const int _UdpAttempts = 2;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="timeoutMs">Timeout of each attempt, in milliseconds (at least 100).</param>
        public DnsClient(int timeoutMs)
        {
            TimeoutMs = Math.Max(100, timeoutMs);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A random message ID.
        /// </summary>
        /// <returns>ID.</returns>
        public static ushort NewId()
        {
            return (ushort)RandomNumberGenerator.GetInt32(0, 65536);
        }

        /// <summary>
        /// Ask a server for one name and type.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="name">Name.</param>
        /// <param name="type">Type.</param>
        /// <param name="recursionDesired">Set RD.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The parsed answer.</returns>
        /// <exception cref="DnsQueryException">Thrown when the server does not answer or the answer is malformed.</exception>
        public async Task<DnsMessage> QueryAsync(IPEndPoint server, string name, DnsRecordTypeEnum type, bool recursionDesired, CancellationToken token)
        {
            byte[] request = DnsMessage.BuildQuery(NewId(), name, type, recursionDesired);
            byte[] response = await ExchangeAsync(server, request, token).ConfigureAwait(false);
            try
            {
                return DnsMessage.Parse(response);
            }
            catch (FormatException e)
            {
                throw new DnsQueryException("The answer from " + server + " for " + name + " is malformed: " + e.Message, e);
            }
        }

        /// <summary>
        /// Send a message and return the answer with the same ID.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="request">Message bytes (the first two are the ID).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer's bytes.</returns>
        /// <exception cref="DnsQueryException">Thrown when the server does not answer.</exception>
        public async Task<byte[]> ExchangeAsync(IPEndPoint server, byte[] request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(server);
            ArgumentNullException.ThrowIfNull(request);
            if (request.Length < 12) throw new ArgumentException("A DNS message is at least 12 bytes.", nameof(request));
            ushort id = (ushort)((request[0] << 8) | request[1]);
            if (request.Length <= _MaxUdpRequest)
            {
                byte[]? udp = await UdpAsync(server, request, id, token).ConfigureAwait(false);
                if (udp != null && (udp[2] & 0x02) == 0) return udp;
            }
            return await TcpAsync(server, request, id, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task<byte[]?> UdpAsync(IPEndPoint server, byte[] request, ushort id, CancellationToken token)
        {
            for (int attempt = 0; attempt < _UdpAttempts; attempt++)
            {
                using Socket socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeoutMs);
                try
                {
                    await socket.ConnectAsync(server, timeout.Token).ConfigureAwait(false);
                    await socket.SendAsync(request, SocketFlags.None, timeout.Token).ConfigureAwait(false);
                    byte[] buffer = new byte[65535];
                    while (true)
                    {
                        int n = await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token).ConfigureAwait(false);
                        if (n < 12) continue;
                        ushort got = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(0, 2));
                        if (got != id || (buffer[2] & 0x80) == 0) continue;
                        return buffer.AsSpan(0, n).ToArray();
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                }
                catch (SocketException)
                {
                    // An ICMP port unreachable or a refused send: try again, then TCP.
                }
            }
            return null;
        }

        private async Task<byte[]> TcpAsync(IPEndPoint server, byte[] request, ushort id, CancellationToken token)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeoutMs);
            try
            {
                using Socket socket = new Socket(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(server, timeout.Token).ConfigureAwait(false);
                using NetworkStream stream = new NetworkStream(socket, true);
                byte[] framed = new byte[request.Length + 2];
                BinaryPrimitives.WriteUInt16BigEndian(framed.AsSpan(0, 2), (ushort)request.Length);
                request.CopyTo(framed, 2);
                await stream.WriteAsync(framed, timeout.Token).ConfigureAwait(false);
                while (true)
                {
                    byte[] lengthBytes = new byte[2];
                    await stream.ReadExactlyAsync(lengthBytes, timeout.Token).ConfigureAwait(false);
                    int length = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);
                    byte[] response = new byte[length];
                    await stream.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);
                    if (length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(0, 2)) == id && (response[2] & 0x80) != 0) return response;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new DnsQueryException("The name server " + server + " did not answer within " + TimeoutMs + " ms.");
            }
            catch (Exception e) when (e is SocketException || e is System.IO.IOException)
            {
                throw new DnsQueryException("Could not reach the name server " + server + ": " + e.Message, e);
            }
        }

        #endregion
    }
}
