namespace Switchboard.Core.Acme.Dns
{
    /// <summary>
    /// DNS resource record types the ACME DNS-01 code reads or writes (RFC 1035 and successors).
    /// </summary>
    internal enum DnsRecordTypeEnum : ushort
    {
        /// <summary>
        /// IPv4 address.
        /// </summary>
        A = 1,
        /// <summary>
        /// Name server.
        /// </summary>
        NS = 2,
        /// <summary>
        /// Canonical name (alias).
        /// </summary>
        CNAME = 5,
        /// <summary>
        /// Start of authority.
        /// </summary>
        SOA = 6,
        /// <summary>
        /// Text strings.
        /// </summary>
        TXT = 16,
        /// <summary>
        /// IPv6 address.
        /// </summary>
        AAAA = 28,
        /// <summary>
        /// EDNS(0) pseudo-record.
        /// </summary>
        OPT = 41,
        /// <summary>
        /// Transaction signature (RFC 8945).
        /// </summary>
        TSIG = 250,
        /// <summary>
        /// Any type (also the class ANY in TSIG and deletes).
        /// </summary>
        ANY = 255
    }
}
