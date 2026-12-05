#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// Outcome of an upgrade tunnel.
    /// </summary>
    public class TunnelResult
    {
        #region Public-Members

        /// <summary>
        /// Origin response status code, or zero when no response head was received.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// True once any bytes were written to the client. When false, the caller may still retry or send an
        /// error response.
        /// </summary>
        public bool ResponseStarted { get; set; } = false;

        /// <summary>
        /// True when the origin accepted the upgrade (101) and the tunnel ran.
        /// </summary>
        public bool Upgraded { get; set; } = false;

        /// <summary>
        /// Phase that failed before a response was relayed: <c>connect</c> or <c>handshake</c>. Null otherwise.
        /// </summary>
        public string? FailedPhase { get; set; } = null;

        /// <summary>
        /// True when the failure was a timeout.
        /// </summary>
        public bool TimedOut { get; set; } = false;

        /// <summary>
        /// Error description, if any.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Bytes relayed from client to origin after the handshake.
        /// </summary>
        public long BytesFromClient { get; set; } = 0;

        /// <summary>
        /// Bytes relayed from origin to client, including the response head.
        /// </summary>
        public long BytesFromOrigin { get; set; } = 0;

        /// <summary>
        /// True when the tunnel ended because of the idle timeout.
        /// </summary>
        public bool IdleClosed { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TunnelResult()
        {
        }

        #endregion
    }
}
