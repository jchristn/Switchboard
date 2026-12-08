#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Text;

    /// <summary>
    /// Reads the server name (SNI, RFC 6066) from the first TLS record a client sends, without terminating TLS. Only the
    /// first record is read, so at most <see cref="MaxRecordBytes"/> bytes are ever needed. Stateless and thread-safe.
    /// </summary>
    public static class TlsClientHelloParser
    {
        #region Public-Members

        /// <summary>
        /// Largest TLS plaintext record: a 5-byte header plus 16384 bytes of payload. Value is 16389.
        /// </summary>
        public const int MaxRecordBytes = 5 + MaxRecordPayload;

        #endregion

        #region Private-Members

        private const int MaxRecordPayload = 16384;
        private const byte ContentTypeHandshake = 0x16;
        private const byte HandshakeTypeClientHello = 0x01;
        private const ushort ExtensionServerName = 0x0000;
        private const byte NameTypeHostName = 0x00;
        private const int MaxHostNameLength = 253;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the server name from the bytes a client sent first.
        /// </summary>
        /// <param name="data">The first bytes of the connection, in order (any length).</param>
        /// <param name="hostName">The host name in lower case without a trailing dot when the result is
        /// <see cref="TlsClientHelloParseResultEnum.Found"/>; otherwise null.</param>
        /// <returns>The result.</returns>
        public static TlsClientHelloParseResultEnum TryReadServerName(ReadOnlySpan<byte> data, out string? hostName)
        {
            hostName = null;
            if (data.Length == 0) return TlsClientHelloParseResultEnum.NeedMoreData;
            if (data[0] != ContentTypeHandshake) return TlsClientHelloParseResultEnum.NotTls;
            if (data.Length >= 2 && data[1] != 0x03) return TlsClientHelloParseResultEnum.NotTls;
            if (data.Length >= 3 && data[2] > 0x04) return TlsClientHelloParseResultEnum.NotTls;
            if (data.Length < 5) return TlsClientHelloParseResultEnum.NeedMoreData;

            int recordLength = (data[3] << 8) | data[4];
            if (recordLength < 4 || recordLength > MaxRecordPayload) return TlsClientHelloParseResultEnum.Malformed;
            if (data.Length < 5 + recordLength) return TlsClientHelloParseResultEnum.NeedMoreData;

            ReadOnlySpan<byte> record = data.Slice(5, recordLength);
            if (record[0] != HandshakeTypeClientHello) return TlsClientHelloParseResultEnum.Malformed;
            int handshakeLength = (record[1] << 16) | (record[2] << 8) | record[3];
            if (handshakeLength < 38) return TlsClientHelloParseResultEnum.Malformed;

            // A ClientHello longer than the first record continues in the next one; read what this record holds.
            bool truncated = handshakeLength > record.Length - 4;
            ReadOnlySpan<byte> body = record.Slice(4, Math.Min(handshakeLength, record.Length - 4));
            return ReadBody(body, truncated, out hostName);
        }

        #endregion

        #region Private-Methods

        private static TlsClientHelloParseResultEnum ReadBody(ReadOnlySpan<byte> body, bool truncated, out string? hostName)
        {
            hostName = null;
            TlsClientHelloParseResultEnum shortResult = truncated ? TlsClientHelloParseResultEnum.NoServerName : TlsClientHelloParseResultEnum.Malformed;

            // client_version (2) + random (32)
            int pos = 34;
            if (body.Length < pos + 1) return shortResult;

            int sessionIdLength = body[pos];
            if (sessionIdLength > 32) return TlsClientHelloParseResultEnum.Malformed;
            pos += 1 + sessionIdLength;

            if (body.Length < pos + 2) return shortResult;
            int cipherSuitesLength = (body[pos] << 8) | body[pos + 1];
            if (cipherSuitesLength < 2 || (cipherSuitesLength & 1) != 0) return TlsClientHelloParseResultEnum.Malformed;
            pos += 2 + cipherSuitesLength;

            if (body.Length < pos + 1) return shortResult;
            int compressionLength = body[pos];
            if (compressionLength < 1) return TlsClientHelloParseResultEnum.Malformed;
            pos += 1 + compressionLength;

            if (body.Length == pos) return TlsClientHelloParseResultEnum.NoServerName;
            if (body.Length < pos + 2) return shortResult;
            int extensionsLength = (body[pos] << 8) | body[pos + 1];
            pos += 2;
            int extensionsEnd = pos + extensionsLength;
            if (extensionsEnd > body.Length)
            {
                if (!truncated) return TlsClientHelloParseResultEnum.Malformed;
                extensionsEnd = body.Length;
            }

            while (pos + 4 <= extensionsEnd)
            {
                int type = (body[pos] << 8) | body[pos + 1];
                int length = (body[pos + 2] << 8) | body[pos + 3];
                pos += 4;
                if (pos + length > extensionsEnd) return shortResult;
                if (type == ExtensionServerName) return ReadServerNameExtension(body.Slice(pos, length), out hostName);
                pos += length;
            }

            if (pos != extensionsEnd && !truncated) return TlsClientHelloParseResultEnum.Malformed;
            return TlsClientHelloParseResultEnum.NoServerName;
        }

        private static TlsClientHelloParseResultEnum ReadServerNameExtension(ReadOnlySpan<byte> extension, out string? hostName)
        {
            hostName = null;
            if (extension.Length < 2) return TlsClientHelloParseResultEnum.Malformed;
            int listLength = (extension[0] << 8) | extension[1];
            if (listLength != extension.Length - 2) return TlsClientHelloParseResultEnum.Malformed;

            int pos = 2;
            while (pos + 3 <= extension.Length)
            {
                byte nameType = extension[pos];
                int nameLength = (extension[pos + 1] << 8) | extension[pos + 2];
                pos += 3;
                if (pos + nameLength > extension.Length) return TlsClientHelloParseResultEnum.Malformed;
                if (nameType == NameTypeHostName)
                {
                    string? name = NormalizeHostName(extension.Slice(pos, nameLength));
                    if (name == null) return TlsClientHelloParseResultEnum.Malformed;
                    hostName = name;
                    return TlsClientHelloParseResultEnum.Found;
                }

                pos += nameLength;
            }

            if (pos != extension.Length) return TlsClientHelloParseResultEnum.Malformed;
            return TlsClientHelloParseResultEnum.NoServerName;
        }

        // RFC 6066: an ASCII DNS host name without a trailing dot. Letters, digits, '-', '_' (seen in practice), and '.'
        // between labels of 1 to 63 characters; stored in lower case.
        private static string? NormalizeHostName(ReadOnlySpan<byte> raw)
        {
            if (raw.Length > 0 && raw[raw.Length - 1] == (byte)'.') raw = raw.Slice(0, raw.Length - 1);
            if (raw.Length == 0 || raw.Length > MaxHostNameLength) return null;

            StringBuilder sb = new StringBuilder(raw.Length);
            int labelLength = 0;
            foreach (byte b in raw)
            {
                char c = (char)b;
                if (c == '.')
                {
                    if (labelLength == 0) return null;
                    labelLength = 0;
                    sb.Append(c);
                    continue;
                }

                bool valid = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!valid) return null;
                labelLength++;
                if (labelLength > 63) return null;
                sb.Append(Char.ToLowerInvariant(c));
            }

            if (labelLength == 0) return null;
            return sb.ToString();
        }

        #endregion
    }
}
