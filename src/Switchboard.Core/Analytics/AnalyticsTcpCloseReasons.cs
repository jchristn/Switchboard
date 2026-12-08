#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// TCP close reasons as stored in the series key (ANALYTICS.md, TCP close reasons and outcomes), with their status
    /// class and outcome group. The values are the contract's <c>CloseReason</c> names, so they stay the same when the
    /// close reason becomes an enumeration.
    /// </summary>
    public static class AnalyticsTcpCloseReasons
    {
        #region Public-Members

        /// <summary>The client closed first, cleanly.</summary>
        public const string ClientFin = "ClientFin";

        /// <summary>The origin closed first, cleanly.</summary>
        public const string OriginFin = "OriginFin";

        /// <summary>The client reset the connection.</summary>
        public const string ClientRst = "ClientRst";

        /// <summary>The origin reset the connection.</summary>
        public const string OriginRst = "OriginRst";

        /// <summary>No bytes either way for IdleTimeoutMs.</summary>
        public const string IdleTimeout = "IdleTimeout";

        /// <summary>Open longer than MaxConnectionLifetimeMs.</summary>
        public const string LifetimeExceeded = "LifetimeExceeded";

        /// <summary>Every origin tried refused the connection.</summary>
        public const string ConnectRefused = "ConnectRefused";

        /// <summary>Every origin tried timed out.</summary>
        public const string ConnectTimeout = "ConnectTimeout";

        /// <summary>The origin host name did not resolve.</summary>
        public const string DnsError = "DnsError";

        /// <summary>Every origin was unhealthy, ejected, or draining.</summary>
        public const string NoHealthyOrigin = "NoHealthyOrigin";

        /// <summary>Closed at accept: the listener's MaxConnections was reached.</summary>
        public const string RejectedLimit = "RejectedLimit";

        /// <summary>Closed at accept: the TCP endpoint IP filter refused the client.</summary>
        public const string RejectedFilter = "RejectedFilter";

        /// <summary>Closed at accept: no TCP endpoint serves the listener.</summary>
        public const string NoEndpoint = "NoEndpoint";

        /// <summary>Closed after DrainTimeoutMs because the endpoint, origin, or listener was drained or changed.</summary>
        public const string Drained = "Drained";

        /// <summary>Closed by instance shutdown.</summary>
        public const string ShutDown = "ShutDown";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Status class of a close reason. Unknown reasons are <see cref="StatusClassEnum.ServerError"/>.
        /// </summary>
        /// <param name="reason">Close reason.</param>
        /// <returns>Status class.</returns>
        public static StatusClassEnum ToStatusClass(string? reason)
        {
            switch (reason)
            {
                case ClientFin:
                case OriginFin:
                case Drained:
                case ShutDown:
                    return StatusClassEnum.Success;
                case ClientRst:
                case IdleTimeout:
                case LifetimeExceeded:
                case RejectedLimit:
                case RejectedFilter:
                case NoEndpoint:
                    return StatusClassEnum.ClientError;
                default:
                    return StatusClassEnum.ServerError;
            }
        }

        /// <summary>
        /// Outcome group of a close reason: <c>Clean</c>, <c>DialFailure</c>, <c>ResetOrTimeout</c>, <c>Rejected</c>,
        /// or <c>Drained</c>. Unknown reasons are <c>ResetOrTimeout</c>.
        /// </summary>
        /// <param name="reason">Close reason.</param>
        /// <returns>Outcome name.</returns>
        public static string ToOutcome(string? reason)
        {
            switch (reason)
            {
                case ClientFin:
                case OriginFin:
                    return "Clean";
                case ConnectRefused:
                case ConnectTimeout:
                case DnsError:
                case NoHealthyOrigin:
                    return "DialFailure";
                case RejectedLimit:
                case RejectedFilter:
                case NoEndpoint:
                    return "Rejected";
                case Drained:
                case ShutDown:
                    return "Drained";
                default:
                    return "ResetOrTimeout";
            }
        }

        /// <summary>
        /// Whether a value is one of the close reasons.
        /// </summary>
        /// <param name="reason">Value.</param>
        /// <returns>True when known.</returns>
        public static bool IsKnown(string? reason)
        {
            switch (reason)
            {
                case ClientFin:
                case OriginFin:
                case ClientRst:
                case OriginRst:
                case IdleTimeout:
                case LifetimeExceeded:
                case ConnectRefused:
                case ConnectTimeout:
                case DnsError:
                case NoHealthyOrigin:
                case RejectedLimit:
                case RejectedFilter:
                case NoEndpoint:
                case Drained:
                case ShutDown:
                    return true;
                default:
                    return false;
            }
        }

        #endregion
    }
}
