#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.IO;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Thrown by <see cref="TcpSessionContext.DialOriginAsync"/> when no origin of the TCP endpoint could be connected
    /// (v7.1, E8). A session handler that lets it escape closes the session with <see cref="Reason"/> as its close reason.
    /// </summary>
    public class TcpOriginDialException : IOException
    {
        #region Public-Members

        /// <summary>
        /// Why no origin was connected: <see cref="TcpCloseReasonEnum.NoHealthyOrigin"/> (none healthy, available, or
        /// under its connection cap), or the last dial failure (<see cref="TcpCloseReasonEnum.ConnectRefused"/>,
        /// <see cref="TcpCloseReasonEnum.ConnectTimeout"/>, <see cref="TcpCloseReasonEnum.DnsError"/>), or
        /// <see cref="TcpCloseReasonEnum.OriginRst"/> when the connected origin failed while the PROXY protocol header was
        /// sent.
        /// </summary>
        public TcpCloseReasonEnum Reason { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reason">Why no origin was connected.</param>
        /// <param name="message">Message.</param>
        public TcpOriginDialException(TcpCloseReasonEnum reason, string message) : base(message)
        {
            Reason = reason;
        }

        /// <summary>
        /// Instantiate with an inner exception.
        /// </summary>
        /// <param name="reason">Why no origin was connected.</param>
        /// <param name="message">Message.</param>
        /// <param name="inner">The exception that caused it; may be null.</param>
        public TcpOriginDialException(TcpCloseReasonEnum reason, string message, Exception? inner) : base(message, inner)
        {
            Reason = reason;
        }

        #endregion
    }
}
