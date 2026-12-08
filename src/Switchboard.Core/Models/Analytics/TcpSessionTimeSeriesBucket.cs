#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// One bucket of the TCP session time series (<c>GET /tcp-sessions/timeseries</c>): the request history bucket
    /// (<see cref="TimeSeriesBucket"/>) for sessions that closed in the bucket, extended with concurrency, bytes, connect
    /// latency, and a count per outcome group. Not thread-safe.
    /// </summary>
    public class TcpSessionTimeSeriesBucket
    {
        #region Public-Members

        /// <summary>
        /// Bucket start (UTC, inclusive).
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Sessions recorded that closed in the bucket.
        /// </summary>
        public long Total { get; set; } = 0;

        /// <summary>
        /// Sessions that did not fail (<see cref="TcpOutcomeEnum.Clean"/> and <see cref="TcpOutcomeEnum.Drained"/>).
        /// </summary>
        public long Success { get; set; } = 0;

        /// <summary>
        /// Failed sessions (<see cref="TcpOutcomeEnum.DialFailure"/>, <see cref="TcpOutcomeEnum.ResetOrTimeout"/>,
        /// <see cref="TcpOutcomeEnum.Rejected"/>).
        /// </summary>
        public long Failure { get; set; } = 0;

        /// <summary>
        /// Average session duration in milliseconds (0 when the bucket is empty).
        /// </summary>
        public double AvgDurationMs { get; set; } = 0;

        /// <summary>
        /// Most stored sessions open at once during the bucket, measured in slots of one sixtieth of the bucket (a session
        /// open at any time during a slot counts for that slot).
        /// </summary>
        public long PeakActiveConnections { get; set; } = 0;

        /// <summary>
        /// Average number of stored sessions open during the bucket (session time overlapping the bucket divided by its
        /// width).
        /// </summary>
        public double AvgActiveConnections { get; set; } = 0;

        /// <summary>
        /// Bytes from clients to origins of the sessions that closed in the bucket.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Bytes from origins to clients of the sessions that closed in the bucket.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Average connect latency in milliseconds of the sessions that reached an origin (0 when none did).
        /// </summary>
        public double AvgConnectLatencyMs { get; set; } = 0;

        /// <summary>
        /// Sessions with outcome <see cref="TcpOutcomeEnum.Clean"/>.
        /// </summary>
        public long Clean { get; set; } = 0;

        /// <summary>
        /// Sessions with outcome <see cref="TcpOutcomeEnum.DialFailure"/>.
        /// </summary>
        public long DialFailure { get; set; } = 0;

        /// <summary>
        /// Sessions with outcome <see cref="TcpOutcomeEnum.ResetOrTimeout"/>.
        /// </summary>
        public long ResetOrTimeout { get; set; } = 0;

        /// <summary>
        /// Sessions with outcome <see cref="TcpOutcomeEnum.Rejected"/>.
        /// </summary>
        public long Rejected { get; set; } = 0;

        /// <summary>
        /// Sessions with outcome <see cref="TcpOutcomeEnum.Drained"/>.
        /// </summary>
        public long Drained { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TcpSessionTimeSeriesBucket()
        {
        }

        #endregion
    }
}
