#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;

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
    /// (the IPv4 one mapped). Stateless and thread-safe.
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

        #endregion

        #region Private-Methods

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
