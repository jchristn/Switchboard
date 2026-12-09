#nullable enable

namespace Switchboard.Core.Tcp
{
    using System.Net;

    /// <summary>
    /// A parsed PROXY protocol version 2 header (<see cref="ProxyProtocolV2.TryParse"/>). TLVs are skipped, not kept.
    /// Immutable once returned; thread-safe to read.
    /// </summary>
    public class ProxyProtocolV2Header
    {
        #region Public-Members

        /// <summary>
        /// The header's command.
        /// </summary>
        public ProxyProtocolV2CommandEnum Command { get; }

        /// <summary>
        /// The client's address and port, or null for a <c>LOCAL</c> command or an address family that carries no IP
        /// address (<c>UNSPEC</c>, <c>UNIX</c>), where the receiver uses the real connection's peer.
        /// </summary>
        public IPEndPoint? Source { get; }

        /// <summary>
        /// The address and port the client connected to at the proxy, or null when <see cref="Source"/> is null.
        /// </summary>
        public IPEndPoint? Destination { get; }

        /// <summary>
        /// Bytes the header takes on the wire: 16 plus its length field. 16 to <see cref="ProxyProtocolV2.MaxHeaderBytes"/>.
        /// </summary>
        public int TotalLength { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="command">Command.</param>
        /// <param name="source">Client address and port; null when the header carries none.</param>
        /// <param name="destination">Destination address and port; null when the header carries none.</param>
        /// <param name="totalLength">Bytes the header takes on the wire.</param>
        public ProxyProtocolV2Header(ProxyProtocolV2CommandEnum command, IPEndPoint? source, IPEndPoint? destination, int totalLength)
        {
            Command = command;
            Source = source;
            Destination = destination;
            TotalLength = totalLength;
        }

        #endregion
    }
}
