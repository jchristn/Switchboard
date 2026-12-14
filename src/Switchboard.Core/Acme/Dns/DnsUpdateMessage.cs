#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;

    /// <summary>
    /// RFC 2136 dynamic update messages that add or delete one TXT record (the value given, leaving the other values of
    /// the record set alone).
    /// </summary>
    internal static class DnsUpdateMessage
    {
        #region Public-Members

        /// <summary>
        /// Class IN.
        /// </summary>
        public const ushort ClassIn = 1;

        /// <summary>
        /// Class NONE (RFC 2136 section 2.5.4: delete an RR from an RRset).
        /// </summary>
        public const ushort ClassNone = 254;

        /// <summary>
        /// Class ANY.
        /// </summary>
        public const ushort ClassAny = 255;

        #endregion

        #region Public-Methods

        /// <summary>
        /// An update that adds the TXT value at the name (section 2.5.1).
        /// </summary>
        /// <param name="id">Message ID.</param>
        /// <param name="zone">Zone.</param>
        /// <param name="name">Record name (inside the zone).</param>
        /// <param name="value">TXT value (at most 255 bytes).</param>
        /// <param name="ttl">TTL, in seconds.</param>
        /// <returns>Message bytes (unsigned).</returns>
        public static byte[] BuildAdd(ushort id, string zone, string name, string value, uint ttl)
        {
            return Build(id, zone, name, value, ClassIn, ttl);
        }

        /// <summary>
        /// An update that deletes the TXT value at the name (section 2.5.4); other values stay.
        /// </summary>
        /// <param name="id">Message ID.</param>
        /// <param name="zone">Zone.</param>
        /// <param name="name">Record name.</param>
        /// <param name="value">TXT value.</param>
        /// <returns>Message bytes (unsigned).</returns>
        public static byte[] BuildDelete(ushort id, string zone, string name, string value)
        {
            return Build(id, zone, name, value, ClassNone, 0);
        }

        #endregion

        #region Private-Methods

        private static byte[] Build(ushort id, string zone, string name, string value, ushort recordClass, uint ttl)
        {
            if (String.IsNullOrWhiteSpace(zone)) throw new ArgumentNullException(nameof(zone));
            if (String.IsNullOrWhiteSpace(name)) throw new ArgumentNullException(nameof(name));
            DnsWireWriter w = new DnsWireWriter();
            w.WriteUInt16(id);
            w.WriteUInt16((ushort)(DnsMessage.OpcodeUpdate << 11));
            w.WriteUInt16(1); // ZOCOUNT
            w.WriteUInt16(0); // PRCOUNT
            w.WriteUInt16(1); // UPCOUNT
            w.WriteUInt16(0); // ADCOUNT

            // Zone section: the zone name, type SOA, class IN.
            w.WriteName(zone);
            w.WriteUInt16((ushort)DnsRecordTypeEnum.SOA);
            w.WriteUInt16(ClassIn);

            // Update section: one TXT record.
            DnsWireWriter rdata = new DnsWireWriter();
            rdata.WriteCharacterString(value);
            byte[] rd = rdata.ToArray();
            w.WriteName(name);
            w.WriteUInt16((ushort)DnsRecordTypeEnum.TXT);
            w.WriteUInt16(recordClass);
            w.WriteUInt32(ttl);
            w.WriteUInt16((ushort)rd.Length);
            w.WriteBytes(rd);
            return w.ToArray();
        }

        #endregion
    }
}
