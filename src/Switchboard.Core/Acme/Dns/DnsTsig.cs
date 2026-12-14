#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Security.Cryptography;

    /// <summary>
    /// Transaction signatures (TSIG, RFC 8945) with HMAC-SHA256 or HMAC-SHA512: signing a request and verifying the
    /// server's signed answer to it.
    /// </summary>
    internal static class DnsTsig
    {
        #region Public-Members

        /// <summary>
        /// Default fudge (allowed clock difference), in seconds.
        /// </summary>
        public const ushort DefaultFudge = 300;

        /// <summary>
        /// TSIG error: bad signature.
        /// </summary>
        public const int BadSig = 16;

        /// <summary>
        /// TSIG error: unknown key.
        /// </summary>
        public const int BadKey = 17;

        /// <summary>
        /// TSIG error: time outside the fudge.
        /// </summary>
        public const int BadTime = 18;

        #endregion

        #region Public-Methods

        /// <summary>
        /// True for a supported algorithm name (<c>hmac-sha256</c>, <c>hmac-sha512</c>, with or without the trailing dot).
        /// </summary>
        /// <param name="algorithm">Algorithm name.</param>
        /// <returns>True when supported.</returns>
        public static bool IsSupported(string? algorithm)
        {
            string a = Normalize(algorithm);
            return a == "hmac-sha256" || a == "hmac-sha512";
        }

        /// <summary>
        /// Compute the MAC.
        /// </summary>
        /// <param name="algorithm">Algorithm name.</param>
        /// <param name="secret">Key.</param>
        /// <param name="data">Data.</param>
        /// <returns>MAC.</returns>
        public static byte[] Mac(string algorithm, byte[] secret, byte[] data)
        {
            return Normalize(algorithm) switch
            {
                "hmac-sha256" => HMACSHA256.HashData(secret, data),
                "hmac-sha512" => HMACSHA512.HashData(secret, data),
                _ => throw new ArgumentException("Unsupported TSIG algorithm '" + algorithm + "': use hmac-sha256 or hmac-sha512.", nameof(algorithm))
            };
        }

        /// <summary>
        /// The TSIG variables (section 4.3.3) appended to the message for the MAC.
        /// </summary>
        /// <param name="keyName">Key name.</param>
        /// <param name="algorithm">Algorithm name.</param>
        /// <param name="timeSigned">Seconds since the epoch.</param>
        /// <param name="fudge">Fudge.</param>
        /// <param name="error">Error.</param>
        /// <param name="otherData">Other data.</param>
        /// <returns>Bytes.</returns>
        public static byte[] Variables(string keyName, string algorithm, long timeSigned, ushort fudge, ushort error, byte[] otherData)
        {
            DnsWireWriter w = new DnsWireWriter();
            w.WriteName(keyName, true);
            w.WriteUInt16(DnsUpdateMessage.ClassAny);
            w.WriteUInt32(0);
            w.WriteName(Normalize(algorithm), true);
            w.WriteUInt48(timeSigned);
            w.WriteUInt16(fudge);
            w.WriteUInt16(error);
            w.WriteUInt16((ushort)otherData.Length);
            w.WriteBytes(otherData);
            return w.ToArray();
        }

        /// <summary>
        /// Sign a message: append a TSIG record to its additional section.
        /// </summary>
        /// <param name="message">Unsigned message.</param>
        /// <param name="keyName">Key name.</param>
        /// <param name="algorithm">Algorithm name.</param>
        /// <param name="secret">Key.</param>
        /// <param name="timeSigned">Seconds since the epoch.</param>
        /// <param name="mac">The MAC, needed to verify the answer.</param>
        /// <param name="fudge">Fudge, in seconds.</param>
        /// <returns>The signed message.</returns>
        public static byte[] Sign(byte[] message, string keyName, string algorithm, byte[] secret, long timeSigned, out byte[] mac, ushort fudge = DefaultFudge)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(secret);
            if (message.Length < 12) throw new ArgumentException("A DNS message is at least 12 bytes.", nameof(message));
            byte[] variables = Variables(keyName, algorithm, timeSigned, fudge, 0, Array.Empty<byte>());
            byte[] signed = new byte[message.Length + variables.Length];
            message.CopyTo(signed, 0);
            variables.CopyTo(signed, message.Length);
            mac = Mac(algorithm, secret, signed);

            ushort id = DnsMessage.ReadUInt16(message, 0);
            ushort arCount = DnsMessage.ReadUInt16(message, 10);
            DnsWireWriter rdata = new DnsWireWriter();
            rdata.WriteName(Normalize(algorithm), true);
            rdata.WriteUInt48(timeSigned);
            rdata.WriteUInt16(fudge);
            rdata.WriteUInt16((ushort)mac.Length);
            rdata.WriteBytes(mac);
            rdata.WriteUInt16(id);
            rdata.WriteUInt16(0);
            rdata.WriteUInt16(0);
            byte[] rd = rdata.ToArray();

            DnsWireWriter w = new DnsWireWriter();
            w.WriteBytes(message);
            w.PatchUInt16(10, (ushort)(arCount + 1));
            w.WriteName(keyName, true);
            w.WriteUInt16((ushort)DnsRecordTypeEnum.TSIG);
            w.WriteUInt16(DnsUpdateMessage.ClassAny);
            w.WriteUInt32(0);
            w.WriteUInt16((ushort)rd.Length);
            w.WriteBytes(rd);
            return w.ToArray();
        }

        /// <summary>
        /// Verify the TSIG on an answer to a signed request (section 5.3): the last additional record must be a TSIG
        /// with the same key and algorithm, no error, and a MAC over the request MAC, the answer without its TSIG, and the
        /// TSIG variables.
        /// </summary>
        /// <param name="response">Answer bytes.</param>
        /// <param name="requestMac">MAC of the request.</param>
        /// <param name="keyName">Key name.</param>
        /// <param name="algorithm">Algorithm name.</param>
        /// <param name="secret">Key.</param>
        /// <returns>Null when it verifies, else why not.</returns>
        public static string? VerifyResponse(byte[] response, byte[] requestMac, string keyName, string algorithm, byte[] secret)
        {
            ArgumentNullException.ThrowIfNull(response);
            ArgumentNullException.ThrowIfNull(requestMac);
            try
            {
                if (!FindLastRecord(response, out int tsigStart, out int arCount) || arCount < 1) return "the answer is not signed";
                int offset = tsigStart;
                string name = DnsMessage.ReadName(response, ref offset);
                ushort type = DnsMessage.ReadUInt16(response, offset);
                if (type != (ushort)DnsRecordTypeEnum.TSIG) return "the answer is not signed";
                if (!String.Equals(name.TrimEnd('.'), keyName.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)) return "the answer is signed with another key (" + name + ")";
                offset += 10; // type, class, TTL, RDLENGTH
                string alg = DnsMessage.ReadName(response, ref offset);
                if (!String.Equals(Normalize(alg), Normalize(algorithm), StringComparison.Ordinal)) return "the answer is signed with another algorithm (" + alg + ")";
                long time = 0;
                for (int i = 0; i < 6; i++) time = (time << 8) | response[offset + i];
                offset += 6;
                ushort fudge = DnsMessage.ReadUInt16(response, offset);
                ushort macSize = DnsMessage.ReadUInt16(response, offset + 2);
                offset += 4;
                if (offset + macSize + 6 > response.Length) return "the answer's signature is truncated";
                byte[] mac = response.AsSpan(offset, macSize).ToArray();
                offset += macSize;
                ushort originalId = DnsMessage.ReadUInt16(response, offset);
                ushort error = DnsMessage.ReadUInt16(response, offset + 2);
                ushort otherLength = DnsMessage.ReadUInt16(response, offset + 4);
                offset += 6;
                if (offset + otherLength > response.Length) return "the answer's signature is truncated";
                byte[] other = response.AsSpan(offset, otherLength).ToArray();
                if (error != 0) return "the server rejected the signature (" + ErrorName(error) + ")";

                byte[] body = response.AsSpan(0, tsigStart).ToArray();
                body[0] = (byte)(originalId >> 8);
                body[1] = (byte)originalId;
                body[10] = (byte)((arCount - 1) >> 8);
                body[11] = (byte)(arCount - 1);
                byte[] variables = Variables(keyName, algorithm, time, fudge, error, other);
                DnsWireWriter w = new DnsWireWriter();
                w.WriteUInt16((ushort)requestMac.Length);
                w.WriteBytes(requestMac);
                w.WriteBytes(body);
                w.WriteBytes(variables);
                byte[] expected = Mac(algorithm, secret, w.ToArray());
                if (!CryptographicOperations.FixedTimeEquals(expected, mac)) return "the answer's signature does not verify";
                return null;
            }
            catch (FormatException e)
            {
                return "the answer is malformed: " + e.Message;
            }
        }

        /// <summary>
        /// The name of a TSIG error code.
        /// </summary>
        /// <param name="error">Code.</param>
        /// <returns>Name.</returns>
        public static string ErrorName(int error)
        {
            return error switch
            {
                BadSig => "BADSIG",
                BadKey => "BADKEY",
                BadTime => "BADTIME",
                22 => "BADTRUNC",
                _ => "error " + error
            };
        }

        #endregion

        #region Private-Methods

        private static string Normalize(string? algorithm)
        {
            return (algorithm ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        }

        // The start of the last resource record in the message, and the additional count.
        private static bool FindLastRecord(byte[] data, out int lastStart, out int arCount)
        {
            lastStart = -1;
            int qd = DnsMessage.ReadUInt16(data, 4);
            int total = DnsMessage.ReadUInt16(data, 6) + DnsMessage.ReadUInt16(data, 8) + DnsMessage.ReadUInt16(data, 10);
            arCount = DnsMessage.ReadUInt16(data, 10);
            int offset = 12;
            for (int i = 0; i < qd; i++)
            {
                DnsMessage.ReadName(data, ref offset);
                offset += 4;
            }
            for (int i = 0; i < total; i++)
            {
                lastStart = offset;
                DnsMessage.ReadName(data, ref offset);
                int rdLength = DnsMessage.ReadUInt16(data, offset + 8);
                offset += 10 + rdLength;
                if (offset > data.Length) throw new FormatException("A record runs past the end of the message.");
            }
            return lastStart >= 0;
        }

        #endregion
    }
}
