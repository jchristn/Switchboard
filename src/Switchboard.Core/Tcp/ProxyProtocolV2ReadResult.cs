#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;

    /// <summary>
    /// What <see cref="ProxyProtocolV2.ReadAsync"/> read from the start of a connection. Immutable once returned.
    /// </summary>
    public class ProxyProtocolV2ReadResult
    {
        #region Public-Members

        /// <summary>
        /// The outcome: <see cref="ProxyProtocolInboundResultEnum.Accepted"/>, <see cref="ProxyProtocolInboundResultEnum.Local"/>,
        /// <see cref="ProxyProtocolInboundResultEnum.Absent"/> (optional reads only), or a failure
        /// (<see cref="ProxyProtocolInboundResultEnum.Invalid"/>, <see cref="ProxyProtocolInboundResultEnum.TooLarge"/>,
        /// <see cref="ProxyProtocolInboundResultEnum.Truncated"/>, <see cref="ProxyProtocolInboundResultEnum.Timeout"/>).
        /// Never <see cref="ProxyProtocolInboundResultEnum.Untrusted"/>: trust is decided before reading.
        /// </summary>
        public ProxyProtocolInboundResultEnum Result { get; }

        /// <summary>
        /// The header, for <see cref="ProxyProtocolInboundResultEnum.Accepted"/> and <see cref="ProxyProtocolInboundResultEnum.Local"/>;
        /// null otherwise.
        /// </summary>
        public ProxyProtocolV2Header? Header { get; }

        /// <summary>
        /// For <see cref="ProxyProtocolInboundResultEnum.Absent"/>: the bytes already read from the connection while
        /// looking for the signature (at most 12), which belong to the client's stream and must be relayed before
        /// anything else. Empty otherwise. Never null.
        /// </summary>
        public byte[] Prefix { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="result">Outcome.</param>
        /// <param name="header">Header; null when none was read.</param>
        /// <param name="prefix">Client bytes read without a header; null is treated as empty.</param>
        public ProxyProtocolV2ReadResult(ProxyProtocolInboundResultEnum result, ProxyProtocolV2Header? header, byte[]? prefix)
        {
            Result = result;
            Header = header;
            Prefix = prefix ?? Array.Empty<byte>();
        }

        #endregion
    }
}
