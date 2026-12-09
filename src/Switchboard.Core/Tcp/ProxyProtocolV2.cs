#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Builds the binary PROXY protocol version 2 header (HAProxy <c>proxy-protocol.txt</c>, section 2.2) that a TCP
    /// endpoint with <c>ProxyProtocol</c> <c>V2</c> sends to the origin before the first relayed byte:
    /// <list type="bullet">
    /// <item>the 12-byte signature <c>0D 0A 0D 0A 00 0D 0A 51 55 49 54 0A</c>;</item>
    /// <item><c>0x21</c> (version 2, command PROXY);</item>
    /// <item><c>0x11</c> (TCP over IPv4) or <c>0x21</c> (TCP over IPv6);</item>
    /// <item>the length of what follows, big-endian;</item>
    /// <item>source address, destination address, source port, destination port (big-endian);</item>
    /// <item>a TLV of type <see cref="ListenerIdTlvType"/> (0xE0) carrying the listener <c>Id</c> in UTF-8, when one
    /// is given.</item>
    /// </list>
    /// IPv4-mapped IPv6 addresses are sent as IPv4. When one address is IPv4 and the other IPv6, both are sent as IPv6
    /// (the IPv4 one mapped). It also reads the header a load balancer sends to a TCP listener with
    /// <c>AcceptProxyProtocol</c> (v7.1, E9): <see cref="TryParse"/> parses bytes in memory and <see cref="ReadAsync"/>
    /// reads exactly one header from a socket, never a byte past it. Stateless and thread-safe.
    /// </summary>
    public static class ProxyProtocolV2
    {
        #region Public-Members

        /// <summary>
        /// TLV type that carries the listener <c>Id</c>: 0xE0, the first of the custom types (0xE0 to 0xEF) the
        /// specification reserves for application use. Receivers that do not know it skip it, as the specification
        /// requires.
        /// </summary>
        public const byte ListenerIdTlvType = 0xE0;

        /// <summary>
        /// Most bytes of the listener <c>Id</c> carried in the TLV. Listener IDs are at most 64 characters of ASCII, so
        /// the value is never cut in practice. Value is 255.
        /// </summary>
        public const int MaxListenerIdBytes = 255;

        /// <summary>
        /// The 12-byte protocol signature.
        /// </summary>
        public static IReadOnlyList<byte> Signature => _Signature;

        /// <summary>
        /// Largest inbound header accepted, in bytes (16 fixed bytes plus the length field). A header whose length field
        /// makes it larger is <see cref="ProxyProtocolV2ParseResultEnum.TooLarge"/>. Value is 65536 (64 KiB).
        /// </summary>
        public const int MaxHeaderBytes = 65536;

        /// <summary>
        /// Bytes before the variable part of a header: the signature, version and command, family and transport, and the
        /// length. Value is 16.
        /// </summary>
        public const int FixedHeaderBytes = 16;

        #endregion

        #region Private-Members

        private static readonly byte[] _Signature = new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the header for one connection.
        /// </summary>
        /// <param name="source">The client's address and port (the accepted socket's remote end point). Cannot be null.</param>
        /// <param name="destination">The address and port the client connected to (the accepted socket's local end
        /// point). Cannot be null.</param>
        /// <param name="listenerId">Listener <c>Id</c> sent in the 0xE0 TLV; null or empty sends no TLV.</param>
        /// <returns>The header bytes. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="source"/> or <paramref name="destination"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when an address is neither IPv4 nor IPv6.</exception>
        public static byte[] Build(IPEndPoint source, IPEndPoint destination, string? listenerId)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(destination);

            IPAddress src = Unmap(source.Address);
            IPAddress dst = Unmap(destination.Address);
            CheckFamily(src, nameof(source));
            CheckFamily(dst, nameof(destination));

            bool ipv6 = src.AddressFamily == AddressFamily.InterNetworkV6 || dst.AddressFamily == AddressFamily.InterNetworkV6;
            if (ipv6)
            {
                if (src.AddressFamily == AddressFamily.InterNetwork) src = src.MapToIPv6();
                if (dst.AddressFamily == AddressFamily.InterNetwork) dst = dst.MapToIPv6();
            }

            byte[] tlv = Array.Empty<byte>();
            if (!String.IsNullOrEmpty(listenerId))
            {
                byte[] value = Encoding.UTF8.GetBytes(listenerId);
                if (value.Length > MaxListenerIdBytes) Array.Resize(ref value, MaxListenerIdBytes);
                tlv = new byte[3 + value.Length];
                tlv[0] = ListenerIdTlvType;
                tlv[1] = (byte)(value.Length >> 8);
                tlv[2] = (byte)(value.Length & 0xFF);
                Buffer.BlockCopy(value, 0, tlv, 3, value.Length);
            }

            int addressLength = ipv6 ? 36 : 12;
            int length = addressLength + tlv.Length;
            byte[] header = new byte[16 + length];
            Buffer.BlockCopy(_Signature, 0, header, 0, 12);
            header[12] = 0x21;
            header[13] = ipv6 ? (byte)0x21 : (byte)0x11;
            header[14] = (byte)(length >> 8);
            header[15] = (byte)(length & 0xFF);

            byte[] srcBytes = src.GetAddressBytes();
            byte[] dstBytes = dst.GetAddressBytes();
            int offset = 16;
            Buffer.BlockCopy(srcBytes, 0, header, offset, srcBytes.Length);
            offset += srcBytes.Length;
            Buffer.BlockCopy(dstBytes, 0, header, offset, dstBytes.Length);
            offset += dstBytes.Length;
            header[offset++] = (byte)(source.Port >> 8);
            header[offset++] = (byte)(source.Port & 0xFF);
            header[offset++] = (byte)(destination.Port >> 8);
            header[offset++] = (byte)(destination.Port & 0xFF);
            if (tlv.Length > 0) Buffer.BlockCopy(tlv, 0, header, offset, tlv.Length);
            return header;
        }

        /// <summary>
        /// Parse a PROXY protocol version 2 header from the start of <paramref name="data"/> (HAProxy
        /// <c>proxy-protocol.txt</c>, section 2.2). Accepted: version 2; the <c>LOCAL</c> command (addresses ignored) and
        /// the <c>PROXY</c> command with TCP over IPv4 (<c>0x11</c>) or IPv6 (<c>0x21</c>), whose addresses are returned,
        /// or with an <c>UNSPEC</c> (<c>0x00</c>) or <c>UNIX</c> stream (<c>0x31</c>) family, returned without
        /// addresses. Rejected as <see cref="ProxyProtocolV2ParseResultEnum.Invalid"/>: any other version, command,
        /// family, or transport (UDP included), and a length shorter than its family's addresses. TLVs are skipped.
        /// Bytes past the header are not looked at. Thread-safe.
        /// </summary>
        /// <param name="data">Bytes received so far, from the first byte of the connection.</param>
        /// <param name="header">The header when the result is <see cref="ProxyProtocolV2ParseResultEnum.Complete"/>;
        /// null otherwise.</param>
        /// <returns>The parse result.</returns>
        public static ProxyProtocolV2ParseResultEnum TryParse(ReadOnlySpan<byte> data, out ProxyProtocolV2Header? header)
        {
            header = null;
            int signatureBytes = Math.Min(data.Length, _Signature.Length);
            for (int i = 0; i < signatureBytes; i++)
            {
                if (data[i] != _Signature[i]) return ProxyProtocolV2ParseResultEnum.NotProxyProtocol;
            }
            if (data.Length < 13) return ProxyProtocolV2ParseResultEnum.Incomplete;

            int version = data[12] >> 4;
            int command = data[12] & 0x0F;
            if (version != 2 || command > 1) return ProxyProtocolV2ParseResultEnum.Invalid;
            if (data.Length < FixedHeaderBytes) return ProxyProtocolV2ParseResultEnum.Incomplete;

            int length = (data[14] << 8) | data[15];
            int total = FixedHeaderBytes + length;
            if (total > MaxHeaderBytes) return ProxyProtocolV2ParseResultEnum.TooLarge;

            byte family = data[13];
            int addressBytes;
            if (command == 0) addressBytes = 0;
            else if (family == 0x11) addressBytes = 12;
            else if (family == 0x21) addressBytes = 36;
            else if (family == 0x31) addressBytes = 216;
            else if (family == 0x00) addressBytes = 0;
            else return ProxyProtocolV2ParseResultEnum.Invalid;
            if (length < addressBytes) return ProxyProtocolV2ParseResultEnum.Invalid;
            if (data.Length < total) return ProxyProtocolV2ParseResultEnum.Incomplete;

            IPEndPoint? source = null;
            IPEndPoint? destination = null;
            if (command == 1 && (family == 0x11 || family == 0x21))
            {
                int size = family == 0x11 ? 4 : 16;
                ReadOnlySpan<byte> body = data.Slice(FixedHeaderBytes);
                IPAddress src = new IPAddress(body.Slice(0, size));
                IPAddress dst = new IPAddress(body.Slice(size, size));
                int srcPort = (body[size * 2] << 8) | body[size * 2 + 1];
                int dstPort = (body[size * 2 + 2] << 8) | body[size * 2 + 3];
                source = new IPEndPoint(Unmap(src), srcPort);
                destination = new IPEndPoint(Unmap(dst), dstPort);
            }

            header = new ProxyProtocolV2Header(
                command == 0 ? ProxyProtocolV2CommandEnum.Local : ProxyProtocolV2CommandEnum.Proxy,
                source,
                destination,
                total);
            return ProxyProtocolV2ParseResultEnum.Complete;
        }

        /// <summary>
        /// Read one PROXY protocol version 2 header from the start of an accepted connection, reading no byte past it.
        /// With <paramref name="optional"/> false, anything but a complete, valid header within
        /// <paramref name="timeoutMs"/> is a failure. With <paramref name="optional"/> true, a connection that sends
        /// nothing in time, closes before sending anything, or whose first bytes are not the signature is
        /// <see cref="ProxyProtocolInboundResultEnum.Absent"/>, with the bytes read so far in
        /// <see cref="ProxyProtocolV2ReadResult.Prefix"/>; one that sent part of the header and then stalls or ends is
        /// still a failure. Thread-safe for different sockets; one socket must be read by one caller.
        /// </summary>
        /// <param name="socket">The accepted socket. Cannot be null.</param>
        /// <param name="optional">True when a missing header is allowed.</param>
        /// <param name="timeoutMs">Longest wait for the whole header, in milliseconds; values below 1 are treated as 1.</param>
        /// <param name="token">Cancels the read (the connection is closing).</param>
        /// <returns>The result. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="socket"/> is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public static async Task<ProxyProtocolV2ReadResult> ReadAsync(Socket socket, bool optional, int timeoutMs, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(socket);

            byte[] buffer = new byte[FixedHeaderBytes];
            int have = 0;
            int want = _Signature.Length;
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(Math.Max(1, timeoutMs));
                try
                {
                    while (true)
                    {
                        // Read only what the current step needs, so nothing after the header is taken from the client's
                        // stream: the signature, then the rest of the fixed part, then the length the header names.
                        while (have < want)
                        {
                            int read = await socket.ReceiveAsync(new Memory<byte>(buffer, have, want - have), SocketFlags.None, timeout.Token).ConfigureAwait(false);
                            if (read == 0)
                            {
                                if (optional && have == 0) return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Absent, null, null);
                                return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Truncated, null, null);
                            }
                            have += read;

                            ProxyProtocolV2ParseResultEnum step = TryParse(new ReadOnlySpan<byte>(buffer, 0, have), out ProxyProtocolV2Header? parsed);
                            switch (step)
                            {
                                case ProxyProtocolV2ParseResultEnum.Complete:
                                    return Accepted(parsed!);
                                case ProxyProtocolV2ParseResultEnum.NotProxyProtocol:
                                    if (optional && have <= _Signature.Length)
                                        return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Absent, null, buffer.AsSpan(0, have).ToArray());
                                    return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Invalid, null, null);
                                case ProxyProtocolV2ParseResultEnum.Invalid:
                                    return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Invalid, null, null);
                                case ProxyProtocolV2ParseResultEnum.TooLarge:
                                    return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.TooLarge, null, null);
                            }
                        }

                        if (want == _Signature.Length)
                        {
                            want = FixedHeaderBytes;
                            continue;
                        }

                        // The fixed part is in and valid: grow to the whole header and read the rest.
                        int total = FixedHeaderBytes + ((buffer[14] << 8) | buffer[15]);
                        if (buffer.Length < total) Array.Resize(ref buffer, total);
                        want = total;
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    if (optional && have == 0) return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Absent, null, null);
                    return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Timeout, null, null);
                }
                catch (SocketException)
                {
                    if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                    return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Truncated, null, null);
                }
                catch (ObjectDisposedException)
                {
                    if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                    return new ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum.Truncated, null, null);
                }
            }
        }

        /// <summary>
        /// The metric label value of an inbound result: lower case with underscores (<c>accepted</c>, <c>local</c>,
        /// <c>absent</c>, <c>untrusted</c>, <c>invalid</c>, <c>too_large</c>, <c>truncated</c>, <c>timeout</c>).
        /// </summary>
        /// <param name="result">Result.</param>
        /// <returns>Label value.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown for an undefined value.</exception>
        public static string LabelOf(ProxyProtocolInboundResultEnum result)
        {
            switch (result)
            {
                case ProxyProtocolInboundResultEnum.Accepted: return "accepted";
                case ProxyProtocolInboundResultEnum.Local: return "local";
                case ProxyProtocolInboundResultEnum.Absent: return "absent";
                case ProxyProtocolInboundResultEnum.Untrusted: return "untrusted";
                case ProxyProtocolInboundResultEnum.Invalid: return "invalid";
                case ProxyProtocolInboundResultEnum.TooLarge: return "too_large";
                case ProxyProtocolInboundResultEnum.Truncated: return "truncated";
                case ProxyProtocolInboundResultEnum.Timeout: return "timeout";
                default:
                    throw new ArgumentOutOfRangeException(nameof(result), result, "Unknown PROXY protocol inbound result.");
            }
        }

        #endregion

        #region Private-Methods

        private static ProxyProtocolV2ReadResult Accepted(ProxyProtocolV2Header header)
        {
            ProxyProtocolInboundResultEnum result = header.Command == ProxyProtocolV2CommandEnum.Local
                ? ProxyProtocolInboundResultEnum.Local
                : ProxyProtocolInboundResultEnum.Accepted;
            return new ProxyProtocolV2ReadResult(result, header, null);
        }

        private static IPAddress Unmap(IPAddress address)
        {
            return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        }

        private static void CheckFamily(IPAddress address, string name)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6)
                throw new ArgumentException("A PROXY protocol v2 header carries IPv4 or IPv6 addresses only; got " + address.AddressFamily + ".", name);
        }

        #endregion
    }
}
