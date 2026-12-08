namespace Switchboard.Core.Tcp
{
    /// <summary>
    /// Result of reading the server name from the first bytes of a TCP connection (<see cref="TlsClientHelloParser"/>).
    /// </summary>
    public enum TlsClientHelloParseResultEnum
    {
        /// <summary>
        /// The bytes so far are the start of a TLS handshake record; more are needed.
        /// </summary>
        NeedMoreData,

        /// <summary>
        /// A ClientHello with a valid host name in its server name extension.
        /// </summary>
        Found,

        /// <summary>
        /// A complete ClientHello without a server name extension (or without a host name in it).
        /// </summary>
        NoServerName,

        /// <summary>
        /// The bytes are not a TLS handshake record.
        /// </summary>
        NotTls,

        /// <summary>
        /// The bytes start like a TLS handshake record but are not a well-formed ClientHello, or its host name is not
        /// valid.
        /// </summary>
        Malformed
    }
}
