namespace Switchboard.Core.Tcp
{
    /// <summary>
    /// Result of <see cref="ProxyProtocolV2.TryParse"/> on the bytes a connection sent first.
    /// </summary>
    public enum ProxyProtocolV2ParseResultEnum
    {
        /// <summary>
        /// A whole, valid header was read.
        /// </summary>
        Complete,
        /// <summary>
        /// The bytes so far are a valid start of a header; more are needed.
        /// </summary>
        Incomplete,
        /// <summary>
        /// The bytes do not start with the 12-byte version 2 signature.
        /// </summary>
        NotProxyProtocol,
        /// <summary>
        /// The signature matches but the header is not valid: a version other than 2, an unknown command, an
        /// unsupported address family or transport, or a length too short for its addresses.
        /// </summary>
        Invalid,
        /// <summary>
        /// The header's length field makes it larger than <see cref="ProxyProtocolV2.MaxHeaderBytes"/>.
        /// </summary>
        TooLarge
    }
}
