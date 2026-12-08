#nullable enable

namespace Switchboard.Core.Analytics
{
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// What the gateway notes about a request while it runs, for its analytics record written when it ends. A mutable
    /// struct held inline by <see cref="Policies.RequestFacts"/>, so noting allocates nothing. Times are
    /// <see cref="System.Diagnostics.Stopwatch"/> timestamps; 0 means not reached.
    /// </summary>
    internal struct AnalyticsRequestMarks
    {
        #region Internal-Members

        /// <summary>Request start.</summary>
        internal long StartTicks;

        /// <summary>First response byte handed to the client.</summary>
        internal long FirstByteTicks;

        /// <summary>Last origin attempt sent.</summary>
        internal long OriginSentTicks;

        /// <summary>Last origin attempt's response headers received.</summary>
        internal long OriginHeadersTicks;

        /// <summary>Who produced the response; null until known.</summary>
        internal ResponseSourceEnum? Source;

        /// <summary>Origin that answered (a DNS instance's parent); null when none.</summary>
        internal string? Origin;

        /// <summary>Protocol the origin answered with.</summary>
        internal ClientHttpVersionEnum? OriginProtocol;

        /// <summary>WebSocket, Sse, or Grpc; null for a plain request.</summary>
        internal AnalyticsProtocolEnum? Special;

        /// <summary>Response body bytes sent; below 0 when the response's Content-Length is used.</summary>
        internal long BytesOut;

        /// <summary>Request body bytes received; below 0 when the request's Content-Length is used.</summary>
        internal long BytesIn;

        /// <summary>gRPC status from the trailers or headers; below 0 when none.</summary>
        internal int GrpcStatus;

        #endregion
    }
}
