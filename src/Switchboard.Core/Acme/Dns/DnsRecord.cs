#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Text;

    /// <summary>
    /// One resource record from a DNS message: the owner name, type, class, TTL, and the record data, raw and (for the
    /// types the ACME code reads) decoded.
    /// </summary>
    internal sealed class DnsRecord
    {
        #region Public-Members

        /// <summary>
        /// Owner name, without the trailing dot, as it appears in the message.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Record type.
        /// </summary>
        public ushort Type { get; }

        /// <summary>
        /// Record class (1 is IN).
        /// </summary>
        public ushort Class { get; }

        /// <summary>
        /// Time to live, in seconds.
        /// </summary>
        public uint Ttl { get; }

        /// <summary>
        /// The record data as it appears on the wire (names inside it may be compressed; use the decoded members).
        /// </summary>
        public byte[] Data { get; }

        /// <summary>
        /// TXT: the character strings, in order. Empty for other types.
        /// </summary>
        public List<string> Strings { get; } = new List<string>();

        /// <summary>
        /// CNAME and NS: the target name; SOA: the primary name server. Null for other types.
        /// </summary>
        public string? Target { get; }

        /// <summary>
        /// A and AAAA: the address. Null for other types.
        /// </summary>
        public IPAddress? Address { get; }

        /// <summary>
        /// TXT: the character strings joined, as a long TXT value is split into 255-byte strings.
        /// </summary>
        public string Text
        {
            get => String.Concat(Strings);
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Owner name.</param>
        /// <param name="type">Type.</param>
        /// <param name="recordClass">Class.</param>
        /// <param name="ttl">TTL.</param>
        /// <param name="data">Raw data.</param>
        /// <param name="strings">TXT strings, or null.</param>
        /// <param name="target">Target name, or null.</param>
        /// <param name="address">Address, or null.</param>
        public DnsRecord(string name, ushort type, ushort recordClass, uint ttl, byte[] data, List<string>? strings, string? target, IPAddress? address)
        {
            Name = name ?? "";
            Type = type;
            Class = recordClass;
            Ttl = ttl;
            Data = data ?? Array.Empty<byte>();
            if (strings != null) Strings.AddRange(strings);
            Target = target;
            Address = address;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Name).Append(' ').Append(Ttl).Append(' ').Append(Enum.IsDefined(typeof(DnsRecordTypeEnum), Type) ? ((DnsRecordTypeEnum)Type).ToString() : "TYPE" + Type);
            if (Type == (ushort)DnsRecordTypeEnum.TXT) sb.Append(" \"").Append(Text).Append('"');
            else if (Target != null) sb.Append(' ').Append(Target);
            else if (Address != null) sb.Append(' ').Append(Address);
            return sb.ToString();
        }

        #endregion
    }
}
