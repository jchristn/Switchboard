namespace Switchboard.Core.Tcp
{
    /// <summary>
    /// The command of a PROXY protocol version 2 header (the low four bits of its thirteenth byte).
    /// </summary>
    public enum ProxyProtocolV2CommandEnum
    {
        /// <summary>
        /// <c>LOCAL</c> (0x0): the connection was opened by the proxy itself, for example a health probe. The receiver
        /// uses the real connection's addresses.
        /// </summary>
        Local = 0,
        /// <summary>
        /// <c>PROXY</c> (0x1): the connection is relayed for a client whose addresses the header carries.
        /// </summary>
        Proxy = 1
    }
}
