namespace Test.Benchmark.Stub
{
    using System;
    using System.Globalization;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;

    /// <summary>
    /// The wire contract between the harness and its TCP stub origins.
    /// </summary>
    /// <remarks>
    /// <list type="number">
    /// <item>A stub that expects a PROXY protocol v2 header reads it first (a connection that closes before sending one,
    /// such as Switchboard's TCP connect health check, is just closed).</item>
    /// <item>The stub sends its greeting, <c>SBTCP {origin} {group} {proxy}\n</c> (<see cref="TcpGreeting"/>).</item>
    /// <item>The client sends one command line, then the command's bytes:
    /// <list type="bullet">
    /// <item><c>ECHO</c>: every byte is echoed until the client half-closes; then the stub half-closes.</item>
    /// <item><c>ONCE {n}</c>: the next n bytes are echoed, then the stub closes first (so TIME_WAIT lands on the
    /// stub's side, not on the client's ephemeral ports).</item>
    /// <item><c>UPLOAD</c>: bytes are read until the client half-closes; the stub answers
    /// <c>{length}:{sha256}\n</c> and closes.</item>
    /// <item><c>DOWNLOAD {size} {seed}</c>: the stub sends the seeded payload (<see cref="PayloadGenerator"/>) and
    /// closes.</item>
    /// </list></item>
    /// </list>
    /// The PROXY v2 header is built and parsed here from the HAProxy specification, never with product code, so the
    /// harness checks Switchboard's header against an independent reading of the format.
    /// </remarks>
    public static class TcpStubProtocol
    {
        #region Public-Members

        /// <summary>
        /// First token of every greeting.
        /// </summary>
        public const string GreetingTag = "SBTCP";

        /// <summary>
        /// Proxy field of a greeting from a stub that expects no PROXY header.
        /// </summary>
        public const string NoProxyHeader = "-";

        /// <summary>
        /// Echo until the client half-closes.
        /// </summary>
        public const string CommandEcho = "ECHO";

        /// <summary>
        /// Echo n bytes, then the stub closes first.
        /// </summary>
        public const string CommandOnce = "ONCE";

        /// <summary>
        /// Read until the client half-closes, answer with the length and SHA-256.
        /// </summary>
        public const string CommandUpload = "UPLOAD";

        /// <summary>
        /// Send a seeded payload, then close.
        /// </summary>
        public const string CommandDownload = "DOWNLOAD";

        /// <summary>
        /// Longest greeting or command line, newline included.
        /// </summary>
        public const int MaxLineBytes = 512;

        /// <summary>
        /// PROXY v2 TLV type carrying the listener identifier (Switchboard's custom type 0xE0).
        /// </summary>
        public const byte ListenerIdTlvType = 0xE0;

        #endregion

        #region Private-Members

        private static readonly byte[] _Signature = new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A };

        #endregion

        #region Public-Methods

        /// <summary>
        /// A command line, newline included, as ASCII bytes.
        /// </summary>
        /// <param name="command">Command word.</param>
        /// <param name="arguments">Arguments, written separated by spaces.</param>
        /// <returns>Bytes. Never null.</returns>
        public static byte[] Command(string command, params long[] arguments)
        {
            StringBuilder sb = new StringBuilder(command);
            foreach (long a in arguments) sb.Append(' ').Append(a.ToString(CultureInfo.InvariantCulture));
            sb.Append('\n');
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Build a PROXY protocol v2 header (PROXY command, TCP over IPv4 or IPv6) with the listener TLV, as the direct
        /// arm sends it to a stub that expects one.
        /// </summary>
        /// <param name="source">Client address and port.</param>
        /// <param name="destination">Address and port the client connected to.</param>
        /// <param name="listenerId">Listener identifier for the 0xE0 TLV; null or empty sends none.</param>
        /// <returns>Header bytes. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an end point is null.</exception>
        public static byte[] BuildProxyV2Header(IPEndPoint source, IPEndPoint destination, string? listenerId)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(destination);
            IPAddress src = source.Address.IsIPv4MappedToIPv6 ? source.Address.MapToIPv4() : source.Address;
            IPAddress dst = destination.Address.IsIPv4MappedToIPv6 ? destination.Address.MapToIPv4() : destination.Address;
            bool ipv6 = src.AddressFamily == AddressFamily.InterNetworkV6 || dst.AddressFamily == AddressFamily.InterNetworkV6;
            if (ipv6)
            {
                src = src.MapToIPv6();
                dst = dst.MapToIPv6();
            }

            byte[] listener = String.IsNullOrEmpty(listenerId) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(listenerId);
            int tlvLength = listener.Length > 0 ? 3 + listener.Length : 0;
            int length = (ipv6 ? 36 : 12) + tlvLength;
            byte[] header = new byte[16 + length];
            Buffer.BlockCopy(_Signature, 0, header, 0, 12);
            header[12] = 0x21;
            header[13] = ipv6 ? (byte)0x21 : (byte)0x11;
            header[14] = (byte)(length >> 8);
            header[15] = (byte)(length & 0xFF);

            int offset = 16;
            byte[] s = src.GetAddressBytes();
            byte[] d = dst.GetAddressBytes();
            Buffer.BlockCopy(s, 0, header, offset, s.Length);
            offset += s.Length;
            Buffer.BlockCopy(d, 0, header, offset, d.Length);
            offset += d.Length;
            header[offset++] = (byte)(source.Port >> 8);
            header[offset++] = (byte)(source.Port & 0xFF);
            header[offset++] = (byte)(destination.Port >> 8);
            header[offset++] = (byte)(destination.Port & 0xFF);
            if (listener.Length > 0)
            {
                header[offset++] = ListenerIdTlvType;
                header[offset++] = (byte)(listener.Length >> 8);
                header[offset++] = (byte)(listener.Length & 0xFF);
                Buffer.BlockCopy(listener, 0, header, offset, listener.Length);
            }
            return header;
        }

        /// <summary>
        /// Describe a received PROXY v2 header for the greeting: <c>v2,{source},{destination},{listener}</c>, or
        /// <c>bad,{reason}</c> when the header does not follow the specification.
        /// </summary>
        /// <param name="head">The first 16 bytes (signature, version and command, family, length).</param>
        /// <param name="body">The <c>length</c> bytes that follow.</param>
        /// <returns>Description without spaces. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static string DescribeProxyV2(byte[] head, byte[] body)
        {
            ArgumentNullException.ThrowIfNull(head);
            ArgumentNullException.ThrowIfNull(body);
            if (head.Length < 16) return "bad,short";
            for (int i = 0; i < 12; i++)
            {
                if (head[i] != _Signature[i]) return "bad,signature";
            }
            if (head[12] != 0x21) return "bad,version-command-" + head[12].ToString("x2", CultureInfo.InvariantCulture);

            int addressLength;
            if (head[13] == 0x11) addressLength = 12;
            else if (head[13] == 0x21) addressLength = 36;
            else return "bad,family-" + head[13].ToString("x2", CultureInfo.InvariantCulture);

            int length = (head[14] << 8) | head[15];
            if (length != body.Length || length < addressLength) return "bad,length";

            int ipBytes = addressLength == 12 ? 4 : 16;
            IPAddress src = new IPAddress(body.AsSpan(0, ipBytes));
            IPAddress dst = new IPAddress(body.AsSpan(ipBytes, ipBytes));
            int srcPort = (body[2 * ipBytes] << 8) | body[2 * ipBytes + 1];
            int dstPort = (body[2 * ipBytes + 2] << 8) | body[2 * ipBytes + 3];

            string listener = "";
            int offset = addressLength;
            while (offset + 3 <= body.Length)
            {
                byte type = body[offset];
                int tlvLength = (body[offset + 1] << 8) | body[offset + 2];
                if (offset + 3 + tlvLength > body.Length) return "bad,tlv-length";
                if (type == ListenerIdTlvType) listener = Encoding.UTF8.GetString(body, offset + 3, tlvLength);
                offset += 3 + tlvLength;
            }
            if (offset != body.Length) return "bad,trailing-bytes";

            return Describe(new IPEndPoint(src, srcPort), new IPEndPoint(dst, dstPort), listener);
        }

        /// <summary>
        /// The description <see cref="DescribeProxyV2"/> gives for a correct header with these values, for the oracle.
        /// </summary>
        /// <param name="source">Client end point.</param>
        /// <param name="destination">Destination end point.</param>
        /// <param name="listenerId">Listener identifier, or empty.</param>
        /// <returns>Description. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an end point is null.</exception>
        public static string Describe(IPEndPoint source, IPEndPoint destination, string listenerId)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(destination);
            return "v2," + Unmapped(source) + "," + Unmapped(destination) + "," + (listenerId ?? "");
        }

        #endregion

        #region Private-Methods

        private static string Unmapped(IPEndPoint endpoint)
        {
            IPAddress address = endpoint.Address.IsIPv4MappedToIPv6 ? endpoint.Address.MapToIPv4() : endpoint.Address;
            return new IPEndPoint(address, endpoint.Port).ToString();
        }

        #endregion
    }
}
