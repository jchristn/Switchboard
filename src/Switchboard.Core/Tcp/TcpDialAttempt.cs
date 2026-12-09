#nullable enable

namespace Switchboard.Core.Tcp
{
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// The result of one dial to a TCP origin (<see cref="TcpProxyService"/>): the connected socket, or the failure.
    /// </summary>
    internal sealed class TcpDialAttempt
    {
        /// <summary>
        /// The connected socket, or null when the dial failed or was cancelled.
        /// </summary>
        internal Socket? Socket { get; set; }

        /// <summary>
        /// The failure (a <see cref="Telemetry.TcpTelemetry.ConnectFailure"/> value), or null on success or
        /// cancellation.
        /// </summary>
        internal string? Failure { get; set; }

        /// <summary>
        /// Milliseconds spent resolving the host name, or null when no lookup was made.
        /// </summary>
        internal double? DnsMs { get; set; }

        /// <summary>
        /// Milliseconds of the TCP handshake, or null when it did not complete.
        /// </summary>
        internal double? TcpConnectMs { get; set; }

        /// <summary>
        /// The origin address and port connected to, or null.
        /// </summary>
        internal IPEndPoint? RemoteEndPoint { get; set; }

        /// <summary>
        /// The origin the socket is connected to, set on the successful attempt a dial returns; null otherwise.
        /// </summary>
        internal OriginServer? Origin { get; set; }
    }
}
