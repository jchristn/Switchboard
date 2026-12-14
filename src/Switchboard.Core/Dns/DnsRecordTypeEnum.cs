namespace Switchboard.Core.Dns
{
    /// <summary>
    /// DNS resource record types understood by <see cref="DnsMessageCodec"/> (RFC 1035, RFC 2782, RFC 3596). Other types
    /// are parsed as records with their raw type number and no decoded data.
    /// </summary>
    public enum DnsRecordTypeEnum : ushort
    {
        /// <summary>
        /// IPv4 address (1).
        /// </summary>
        A = 1,
        /// <summary>
        /// Canonical name alias (5).
        /// </summary>
        CNAME = 5,
        /// <summary>
        /// IPv6 address (28).
        /// </summary>
        AAAA = 28,
        /// <summary>
        /// Service locator (33): priority, weight, port, and target host.
        /// </summary>
        SRV = 33
    }
}
