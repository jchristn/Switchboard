#nullable enable

namespace Switchboard.Core.Dns
{
    using System.Net;

    /// <summary>
    /// One resource record of a DNS message. The data members that apply to the record's type are set; the others keep
    /// their defaults.
    /// </summary>
    public class DnsResourceRecord
    {
        #region Public-Members

        /// <summary>
        /// Owner name, without the trailing dot. Never null.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Record type number (see <see cref="DnsRecordTypeEnum"/> for the decoded ones).
        /// </summary>
        public ushort Type { get; set; } = 0;

        /// <summary>
        /// Record class (1 is IN).
        /// </summary>
        public ushort Class { get; set; } = 1;

        /// <summary>
        /// Time to live in seconds.
        /// </summary>
        public uint Ttl { get; set; } = 0;

        /// <summary>
        /// For A and AAAA records, the address; otherwise null.
        /// </summary>
        public IPAddress? Address { get; set; } = null;

        /// <summary>
        /// For SRV records, the priority (lower is preferred).
        /// </summary>
        public ushort Priority { get; set; } = 0;

        /// <summary>
        /// For SRV records, the relative weight among records of the same priority.
        /// </summary>
        public ushort Weight { get; set; } = 0;

        /// <summary>
        /// For SRV records, the port.
        /// </summary>
        public ushort Port { get; set; } = 0;

        /// <summary>
        /// For SRV records the target host, for CNAME records the canonical name, without the trailing dot (an SRV target
        /// of "." is the empty string); otherwise null.
        /// </summary>
        public string? Target { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DnsResourceRecord()
        {
        }

        #endregion
    }
}
