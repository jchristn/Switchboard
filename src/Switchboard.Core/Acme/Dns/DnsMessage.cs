#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Text;

    /// <summary>
    /// A parsed DNS message (RFC 1035 section 4.1), and the queries the ACME DNS-01 code sends. Parsing follows name
    /// compression and decodes TXT, CNAME, NS, SOA, A, and AAAA data; other records keep their raw data.
    /// </summary>
    internal sealed class DnsMessage
    {
        #region Public-Members

        /// <summary>
        /// Response code: no error.
        /// </summary>
        public const int RcodeNoError = 0;

        /// <summary>
        /// Response code: the name does not exist.
        /// </summary>
        public const int RcodeNameError = 3;

        /// <summary>
        /// Opcode of a standard query.
        /// </summary>
        public const int OpcodeQuery = 0;

        /// <summary>
        /// Opcode of a dynamic update (RFC 2136).
        /// </summary>
        public const int OpcodeUpdate = 5;

        /// <summary>
        /// Message ID.
        /// </summary>
        public ushort Id { get; private set; }

        /// <summary>
        /// The flags word (QR, opcode, AA, TC, RD, RA, Z, rcode).
        /// </summary>
        public ushort Flags { get; private set; }

        /// <summary>
        /// True for a response.
        /// </summary>
        public bool IsResponse
        {
            get => (Flags & 0x8000) != 0;
        }

        /// <summary>
        /// Opcode.
        /// </summary>
        public int Opcode
        {
            get => (Flags >> 11) & 0xF;
        }

        /// <summary>
        /// True when the answer is authoritative.
        /// </summary>
        public bool Authoritative
        {
            get => (Flags & 0x0400) != 0;
        }

        /// <summary>
        /// True when the message was truncated (retry over TCP).
        /// </summary>
        public bool Truncated
        {
            get => (Flags & 0x0200) != 0;
        }

        /// <summary>
        /// Response code (the low four bits; the TSIG error is separate).
        /// </summary>
        public int Rcode
        {
            get => Flags & 0xF;
        }

        /// <summary>
        /// Question names and types.
        /// </summary>
        public List<KeyValuePair<string, ushort>> Questions { get; } = new List<KeyValuePair<string, ushort>>();

        /// <summary>
        /// Answer section (in an update, the prerequisite section).
        /// </summary>
        public List<DnsRecord> Answers { get; } = new List<DnsRecord>();

        /// <summary>
        /// Authority section (in an update, the update section).
        /// </summary>
        public List<DnsRecord> Authorities { get; } = new List<DnsRecord>();

        /// <summary>
        /// Additional section.
        /// </summary>
        public List<DnsRecord> Additionals { get; } = new List<DnsRecord>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build a standard query for one name and type.
        /// </summary>
        /// <param name="id">Message ID.</param>
        /// <param name="name">Name.</param>
        /// <param name="type">Type.</param>
        /// <param name="recursionDesired">Set RD (ask a recursive resolver); clear it to ask an authoritative server.</param>
        /// <returns>Message bytes.</returns>
        public static byte[] BuildQuery(ushort id, string name, DnsRecordTypeEnum type, bool recursionDesired)
        {
            DnsWireWriter w = new DnsWireWriter();
            w.WriteUInt16(id);
            w.WriteUInt16((ushort)(recursionDesired ? 0x0100 : 0));
            w.WriteUInt16(1);
            w.WriteUInt16(0);
            w.WriteUInt16(0);
            w.WriteUInt16(0);
            w.WriteName(name);
            w.WriteUInt16((ushort)type);
            w.WriteUInt16(1);
            return w.ToArray();
        }

        /// <summary>
        /// Parse a message.
        /// </summary>
        /// <param name="data">Message bytes.</param>
        /// <returns>The message.</returns>
        /// <exception cref="FormatException">Thrown when the bytes are not a well-formed DNS message.</exception>
        public static DnsMessage Parse(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (data.Length < 12) throw new FormatException("A DNS message is at least 12 bytes; got " + data.Length + ".");
            DnsMessage m = new DnsMessage();
            m.Id = ReadUInt16(data, 0);
            m.Flags = ReadUInt16(data, 2);
            int qd = ReadUInt16(data, 4);
            int an = ReadUInt16(data, 6);
            int ns = ReadUInt16(data, 8);
            int ar = ReadUInt16(data, 10);
            int offset = 12;
            for (int i = 0; i < qd; i++)
            {
                string name = ReadName(data, ref offset);
                Need(data, offset, 4);
                ushort type = ReadUInt16(data, offset);
                offset += 4;
                m.Questions.Add(new KeyValuePair<string, ushort>(name, type));
            }
            for (int i = 0; i < an; i++) m.Answers.Add(ReadRecord(data, ref offset));
            for (int i = 0; i < ns; i++) m.Authorities.Add(ReadRecord(data, ref offset));
            for (int i = 0; i < ar; i++) m.Additionals.Add(ReadRecord(data, ref offset));
            return m;
        }

        /// <summary>
        /// Read a 16-bit big-endian integer.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <param name="offset">Offset.</param>
        /// <returns>Value.</returns>
        public static ushort ReadUInt16(byte[] data, int offset)
        {
            Need(data, offset, 2);
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        /// <summary>
        /// Read a possibly compressed name starting at <paramref name="offset"/> and advance past it.
        /// </summary>
        /// <param name="data">Message bytes.</param>
        /// <param name="offset">Offset; advanced past the name.</param>
        /// <returns>Name without the trailing dot; empty for the root.</returns>
        /// <exception cref="FormatException">Thrown for a malformed name or a pointer loop.</exception>
        public static string ReadName(byte[] data, ref int offset)
        {
            StringBuilder sb = new StringBuilder();
            int position = offset;
            bool jumped = false;
            int jumps = 0;
            while (true)
            {
                Need(data, position, 1);
                byte len = data[position];
                if ((len & 0xC0) == 0xC0)
                {
                    Need(data, position, 2);
                    int pointer = ((len & 0x3F) << 8) | data[position + 1];
                    if (!jumped) offset = position + 2;
                    jumped = true;
                    if (++jumps > 64 || pointer >= data.Length) throw new FormatException("A DNS name has a compression loop or a bad pointer.");
                    position = pointer;
                    continue;
                }
                if ((len & 0xC0) != 0) throw new FormatException("A DNS name has an unknown label type.");
                if (len == 0)
                {
                    if (!jumped) offset = position + 1;
                    break;
                }
                Need(data, position + 1, len);
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.ASCII.GetString(data, position + 1, len));
                if (sb.Length > 255) throw new FormatException("A DNS name is longer than 255 bytes.");
                position += 1 + len;
            }
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static DnsRecord ReadRecord(byte[] data, ref int offset)
        {
            string name = ReadName(data, ref offset);
            Need(data, offset, 10);
            ushort type = ReadUInt16(data, offset);
            ushort cls = ReadUInt16(data, offset + 2);
            uint ttl = (uint)((data[offset + 4] << 24) | (data[offset + 5] << 16) | (data[offset + 6] << 8) | data[offset + 7]);
            int rdLength = ReadUInt16(data, offset + 8);
            offset += 10;
            Need(data, offset, rdLength);
            int rdStart = offset;
            byte[] raw = new byte[rdLength];
            Array.Copy(data, rdStart, raw, 0, rdLength);
            offset += rdLength;

            List<string>? strings = null;
            string? target = null;
            IPAddress? address = null;
            switch ((DnsRecordTypeEnum)type)
            {
                case DnsRecordTypeEnum.TXT:
                    strings = new List<string>();
                    int p = 0;
                    while (p < raw.Length)
                    {
                        int l = raw[p];
                        if (p + 1 + l > raw.Length) throw new FormatException("A TXT record's character string runs past its data.");
                        strings.Add(Encoding.UTF8.GetString(raw, p + 1, l));
                        p += 1 + l;
                    }
                    break;
                case DnsRecordTypeEnum.CNAME:
                case DnsRecordTypeEnum.NS:
                case DnsRecordTypeEnum.SOA:
                    int nameOffset = rdStart;
                    target = ReadName(data, ref nameOffset);
                    break;
                case DnsRecordTypeEnum.A:
                    if (rdLength == 4) address = new IPAddress(raw);
                    break;
                case DnsRecordTypeEnum.AAAA:
                    if (rdLength == 16) address = new IPAddress(raw);
                    break;
            }
            return new DnsRecord(name, type, cls, ttl, raw, strings, target, address);
        }

        private static void Need(byte[] data, int offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > data.Length) throw new FormatException("A DNS message ended early.");
        }

        #endregion
    }
}
