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

        /// <summary>Open SSE stream cell, closed when the request ends; null when the response is not an event stream.</summary>
        internal AnalyticsOpenCell? SseCell;

        /// <summary>In-flight cell of the request's listener and endpoint, closed when the request ends; null until matched.</summary>
        internal AnalyticsOpenCell? InFlightCell;

        /// <summary>Requests in flight in the request's listener and endpoint when it was matched, itself included.</summary>
        internal long Concurrent;

        /// <summary>
        /// Microseconds the last origin attempt waited in the origin handler's queue for a connection, written by
        /// <see cref="OriginQueueTimeListener"/>; 0 when it did not wait.
        /// </summary>
        internal long OriginQueueMicros;

        /// <summary>
        /// The request carried an <c>Origin</c> the enabled CORS policy does not allow, so the response went out without
        /// CORS headers and a browser will not hand it to the page; recorded with source <c>Cors</c> unless Switchboard
        /// refused the request for another reason.
        /// </summary>
        internal bool CorsRejected;

        /// <summary>
        /// The WebSocket tunnel opened (the origin's 101); 0 when no tunnel opened. Read for the completion summary's tunnel
        /// duration (plan item E6).
        /// </summary>
        internal long UpgradedTicks;

        /// <summary>
        /// The <c>policy</c> label of the response Switchboard produced itself (<c>TelemetryLabels.Policy</c>), or null when
        /// none; the completion summary's error category (plan item E6). Constant strings only.
        /// </summary>
        internal string? Policy;

        /// <summary>
        /// The status to report when the client went away before the response was complete (the status already sent, or 499
        /// when no response was started, as request history records it); 0 when the client stayed (plan item E6).
        /// </summary>
        internal int ClientAbortStatus;

        /// <summary>
        /// Trace ID of the last origin attempt's span; default when none was started. A struct, so noting it allocates
        /// nothing (plan item E6).
        /// </summary>
        internal System.Diagnostics.ActivityTraceId TraceId;

        #endregion
    }
}
