#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// One instance's readings of one gauge in one tier bucket, for one combination of the gauge's dimensions, as the
    /// gauge sampler (F3) stores them: last, minimum, maximum, sum, and count. Dimensions a gauge does not have are null.
    /// </summary>
    public sealed class AnalyticsGaugeSample
    {
        #region Public-Members

        /// <summary>
        /// Tier: bucket width in minutes (1, 15, 60, or 360).
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Instance that took the readings.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// Gauge name (<see cref="AnalyticsGaugeNames"/>).
        /// </summary>
        public string Gauge { get; set; } = "";

        /// <summary>
        /// Listener identifier, or null.
        /// </summary>
        public string? Listener { get; set; } = null;

        /// <summary>
        /// Protocol name, or null.
        /// </summary>
        public string? Protocol { get; set; } = null;

        /// <summary>
        /// Endpoint identifier, or null.
        /// </summary>
        public string? Endpoint { get; set; } = null;

        /// <summary>
        /// Origin identifier, or null.
        /// </summary>
        public string? Origin { get; set; } = null;

        /// <summary>
        /// Certificate name (its first DNS name), or null.
        /// </summary>
        public string? Certificate { get; set; } = null;

        /// <summary>
        /// Last reading in the bucket.
        /// </summary>
        public double Last { get; set; } = 0;

        /// <summary>
        /// Smallest reading.
        /// </summary>
        public double Min { get; set; } = 0;

        /// <summary>
        /// Largest reading.
        /// </summary>
        public double Max { get; set; } = 0;

        /// <summary>
        /// Sum of the readings.
        /// </summary>
        public double Sum { get; set; } = 0;

        /// <summary>
        /// Number of readings; 0 is a gap.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Time of the last reading, UTC.
        /// </summary>
        public DateTime LastSampleUtc { get; set; } = DateTime.MinValue;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugeSample()
        {
        }

        #endregion
    }
}
