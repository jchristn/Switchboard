#nullable enable

namespace Switchboard.Core.Dns
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;

    /// <summary>
    /// Builds DNS queries and parses DNS messages (RFC 1035 section 4, with SRV from RFC 2782 and AAAA from RFC 3596):
    /// the header, the question, and the answer, authority, and additional sections, following name compression pointers
    /// (with a bound on jumps, so a pointer loop fails instead of hanging). Also encodes responses, with or without name
    /// compression, for tests and test servers. Stateless and thread-safe.
    /// </summary>
    public static class DnsMessageCodec
    {
        #region Public-Members

        /// <summary>
        /// Longest name in wire form: 255 bytes.
        /// </summary>
        public const int MaxNameLength = 255;

        /// <summary>
        /// Longest label: 63 bytes.
        /// </summary>
        public const int MaxLabelLength = 63;

        #endregion

        #region Private-Members

        private const int HeaderLength = 12;
        private const int MaxPointerJumps = 64;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build a standard query (one question, class IN, recursion desired).
        /// </summary>
        /// <param name="id">Message ID.</param>
        /// <param name="name">Name to ask about; a trailing dot is optional. Cannot be null or empty.</param>
        /// <param name="type">Record type.</param>
        /// <returns>The query in wire form.</returns>
        /// <exception cref="ArgumentNullException">Thrown when name is null or empty.</exception>
        /// <exception cref="DnsFormatException">Thrown when a label is empty or longer than 63 bytes, or the name is longer than 255 bytes.</exception>
        public static byte[] BuildQuery(ushort id, string name, DnsRecordTypeEnum type)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            List<byte> bytes = new List<byte>(HeaderLength + name.Length + 6);
            WriteUInt16(bytes, id);
            WriteUInt16(bytes, 0x0100); // standard query, recursion desired
            WriteUInt16(bytes, 1);
            WriteUInt16(bytes, 0);
            WriteUInt16(bytes, 0);
            WriteUInt16(bytes, 0);
            WriteName(bytes, name, null);
            WriteUInt16(bytes, (ushort)type);
            WriteUInt16(bytes, 1);
            return bytes.ToArray();
        }

        /// <summary>
        /// Parse a DNS message.
        /// </summary>
        /// <param name="message">The message in wire form. Cannot be null.</param>
        /// <returns>The parsed message. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when message is null.</exception>
        /// <exception cref="DnsFormatException">Thrown when the message is truncated or malformed.</exception>
        public static DnsResponse Parse(byte[] message)
        {
            ArgumentNullException.ThrowIfNull(message);
            return Parse(message, message.Length);
        }

        /// <summary>
        /// Parse the first <paramref name="length"/> bytes of a buffer as a DNS message.
        /// </summary>
        /// <param name="buffer">Buffer. Cannot be null.</param>
        /// <param name="length">Message length.</param>
        /// <returns>The parsed message. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when buffer is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when length is negative or past the buffer.</exception>
        /// <exception cref="DnsFormatException">Thrown when the message is truncated or malformed.</exception>
        public static DnsResponse Parse(byte[] buffer, int length)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (length < 0 || length > buffer.Length) throw new ArgumentOutOfRangeException(nameof(length));
            if (length < HeaderLength) throw new DnsFormatException("The message is shorter than a DNS header (" + length + " bytes).");

            ReadOnlySpan<byte> m = new ReadOnlySpan<byte>(buffer, 0, length);
            DnsResponse response = new DnsResponse();
            response.Id = BinaryPrimitives.ReadUInt16BigEndian(m);
            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(2));
            response.IsResponse = (flags & 0x8000) != 0;
            response.Truncated = (flags & 0x0200) != 0;
            response.ResponseCode = flags & 0x000F;
            int qd = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(4));
            int an = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(6));
            int ns = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(8));
            int ar = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(10));

            int offset = HeaderLength;
            for (int i = 0; i < qd; i++)
            {
                string name = ReadName(m, ref offset);
                Need(m, offset, 4);
                ushort type = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(offset));
                offset += 4;
                if (i == 0)
                {
                    response.QuestionName = name;
                    response.QuestionType = type;
                }
            }

            try
            {
                for (int i = 0; i < an; i++) response.Answers.Add(ReadRecord(m, ref offset));
                for (int i = 0; i < ns; i++) response.Authorities.Add(ReadRecord(m, ref offset));
                for (int i = 0; i < ar; i++) response.Additionals.Add(ReadRecord(m, ref offset));
            }
            catch (DnsFormatException) when (response.Truncated)
            {
                // A truncated UDP answer may end mid-record; the caller asks again over TCP.
            }

            return response;
        }

        /// <summary>
        /// Encode a response, for tests and test servers. The question is written when <see cref="DnsResponse.QuestionName"/>
        /// is set. With <paramref name="compress"/>, names repeat as compression pointers to earlier names and suffixes.
        /// A and AAAA records write <see cref="DnsResourceRecord.Address"/>, SRV records priority, weight, port, and target,
        /// CNAME records the target; other types have empty data.
        /// </summary>
        /// <param name="response">Response. Cannot be null.</param>
        /// <param name="compress">True to compress names.</param>
        /// <returns>The message in wire form.</returns>
        /// <exception cref="ArgumentNullException">Thrown when response is null.</exception>
        /// <exception cref="DnsFormatException">Thrown when a name is invalid or an address does not match its record type.</exception>
        public static byte[] EncodeResponse(DnsResponse response, bool compress)
        {
            ArgumentNullException.ThrowIfNull(response);
            List<byte> bytes = new List<byte>(512);
            Dictionary<string, int>? offsets = compress ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;

            ushort flags = 0x8180; // response, recursion desired and available
            if (response.Truncated) flags |= 0x0200;
            flags |= (ushort)(response.ResponseCode & 0x0F);
            WriteUInt16(bytes, response.Id);
            WriteUInt16(bytes, flags);
            WriteUInt16(bytes, (ushort)(response.QuestionName != null ? 1 : 0));
            WriteUInt16(bytes, (ushort)response.Answers.Count);
            WriteUInt16(bytes, (ushort)response.Authorities.Count);
            WriteUInt16(bytes, (ushort)response.Additionals.Count);

            if (response.QuestionName != null)
            {
                WriteName(bytes, response.QuestionName, offsets);
                WriteUInt16(bytes, response.QuestionType);
                WriteUInt16(bytes, 1);
            }

            foreach (DnsResourceRecord record in response.Answers) WriteRecord(bytes, record, offsets);
            foreach (DnsResourceRecord record in response.Authorities) WriteRecord(bytes, record, offsets);
            foreach (DnsResourceRecord record in response.Additionals) WriteRecord(bytes, record, offsets);
            return bytes.ToArray();
        }

        #endregion

        #region Private-Methods

        private static DnsResourceRecord ReadRecord(ReadOnlySpan<byte> m, ref int offset)
        {
            DnsResourceRecord record = new DnsResourceRecord();
            record.Name = ReadName(m, ref offset);
            Need(m, offset, 10);
            record.Type = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(offset));
            record.Class = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(offset + 2));
            record.Ttl = BinaryPrimitives.ReadUInt32BigEndian(m.Slice(offset + 4));
            int rdLength = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(offset + 8));
            offset += 10;
            Need(m, offset, rdLength);
            int dataStart = offset;
            int dataEnd = offset + rdLength;

            switch ((DnsRecordTypeEnum)record.Type)
            {
                case DnsRecordTypeEnum.A:
                    if (rdLength != 4) throw new DnsFormatException("An A record has " + rdLength + " data bytes; expected 4.");
                    record.Address = new IPAddress(m.Slice(dataStart, 4));
                    break;
                case DnsRecordTypeEnum.AAAA:
                    if (rdLength != 16) throw new DnsFormatException("An AAAA record has " + rdLength + " data bytes; expected 16.");
                    record.Address = new IPAddress(m.Slice(dataStart, 16));
                    break;
                case DnsRecordTypeEnum.SRV:
                    if (rdLength < 7) throw new DnsFormatException("An SRV record has " + rdLength + " data bytes; expected at least 7.");
                    record.Priority = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(dataStart));
                    record.Weight = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(dataStart + 2));
                    record.Port = BinaryPrimitives.ReadUInt16BigEndian(m.Slice(dataStart + 4));
                    int targetOffset = dataStart + 6;
                    record.Target = ReadName(m, ref targetOffset);
                    if (targetOffset > dataEnd) throw new DnsFormatException("An SRV record's target runs past its data.");
                    break;
                case DnsRecordTypeEnum.CNAME:
                    int cnameOffset = dataStart;
                    record.Target = ReadName(m, ref cnameOffset);
                    if (cnameOffset > dataEnd) throw new DnsFormatException("A CNAME record's name runs past its data.");
                    break;
            }

            offset = dataEnd;
            return record;
        }

        // Read a possibly compressed name at offset; offset moves past the name as it appears at that place (two bytes for
        // a pointer). Labels are joined with dots and no trailing dot; the root name is the empty string.
        private static string ReadName(ReadOnlySpan<byte> m, ref int offset)
        {
            StringBuilder name = new StringBuilder();
            int position = offset;
            int end = -1;
            int jumps = 0;
            int wireLength = 0;

            while (true)
            {
                Need(m, position, 1);
                byte length = m[position];
                if ((length & 0xC0) == 0xC0)
                {
                    Need(m, position, 2);
                    int pointer = ((length & 0x3F) << 8) | m[position + 1];
                    if (end < 0) end = position + 2;
                    if (++jumps > MaxPointerJumps) throw new DnsFormatException("A name has too many compression pointers (a pointer loop).");
                    if (pointer >= m.Length) throw new DnsFormatException("A compression pointer points past the end of the message.");
                    position = pointer;
                    continue;
                }

                if ((length & 0xC0) != 0) throw new DnsFormatException("A label has the reserved length prefix 0x" + length.ToString("X2") + ".");

                position++;
                if (length == 0) break;

                Need(m, position, length);
                wireLength += length + 1;
                if (wireLength + 1 > MaxNameLength) throw new DnsFormatException("A name is longer than " + MaxNameLength + " bytes.");
                if (name.Length > 0) name.Append('.');
                name.Append(Encoding.ASCII.GetString(m.Slice(position, length)));
                position += length;
            }

            offset = end >= 0 ? end : position;
            return name.ToString();
        }

        private static void WriteRecord(List<byte> bytes, DnsResourceRecord record, Dictionary<string, int>? offsets)
        {
            WriteName(bytes, record.Name, offsets);
            WriteUInt16(bytes, record.Type);
            WriteUInt16(bytes, record.Class);
            WriteUInt16(bytes, (ushort)(record.Ttl >> 16));
            WriteUInt16(bytes, (ushort)(record.Ttl & 0xFFFF));
            int lengthAt = bytes.Count;
            WriteUInt16(bytes, 0);
            int dataStart = bytes.Count;

            switch ((DnsRecordTypeEnum)record.Type)
            {
                case DnsRecordTypeEnum.A:
                case DnsRecordTypeEnum.AAAA:
                    if (record.Address == null) throw new DnsFormatException("An address record has no address.");
                    AddressFamily expected = record.Type == (ushort)DnsRecordTypeEnum.A ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
                    if (record.Address.AddressFamily != expected) throw new DnsFormatException("Address " + record.Address + " does not match the record type.");
                    bytes.AddRange(record.Address.GetAddressBytes());
                    break;
                case DnsRecordTypeEnum.SRV:
                    WriteUInt16(bytes, record.Priority);
                    WriteUInt16(bytes, record.Weight);
                    WriteUInt16(bytes, record.Port);
                    WriteName(bytes, record.Target ?? "", offsets);
                    break;
                case DnsRecordTypeEnum.CNAME:
                    WriteName(bytes, record.Target ?? "", offsets);
                    break;
            }

            int dataLength = bytes.Count - dataStart;
            bytes[lengthAt] = (byte)(dataLength >> 8);
            bytes[lengthAt + 1] = (byte)(dataLength & 0xFF);
        }

        private static void WriteName(List<byte> bytes, string name, Dictionary<string, int>? offsets)
        {
            string trimmed = name.EndsWith('.') ? name.Substring(0, name.Length - 1) : name;
            if (trimmed.Length == 0)
            {
                bytes.Add(0);
                return;
            }

            string[] labels = trimmed.Split('.');
            int wireLength = 1;
            for (int i = 0; i < labels.Length; i++)
            {
                string suffix = String.Join(".", labels, i, labels.Length - i);
                if (offsets != null && offsets.TryGetValue(suffix, out int pointer))
                {
                    WriteUInt16(bytes, (ushort)(0xC000 | pointer));
                    return;
                }

                byte[] label = Encoding.ASCII.GetBytes(labels[i]);
                if (label.Length == 0) throw new DnsFormatException("Name '" + name + "' has an empty label.");
                if (label.Length > MaxLabelLength) throw new DnsFormatException("Name '" + name + "' has a label longer than " + MaxLabelLength + " bytes.");
                wireLength += label.Length + 1;
                if (wireLength > MaxNameLength) throw new DnsFormatException("Name '" + name + "' is longer than " + MaxNameLength + " bytes.");
                if (offsets != null && bytes.Count < 0x3FFF) offsets[suffix] = bytes.Count;
                bytes.Add((byte)label.Length);
                bytes.AddRange(label);
            }

            bytes.Add(0);
        }

        private static void WriteUInt16(List<byte> bytes, ushort value)
        {
            bytes.Add((byte)(value >> 8));
            bytes.Add((byte)(value & 0xFF));
        }

        private static void Need(ReadOnlySpan<byte> m, int offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > m.Length)
                throw new DnsFormatException("The message ends early (needed " + count + " byte(s) at offset " + offset + " of " + m.Length + ").");
        }

        #endregion
    }
}
