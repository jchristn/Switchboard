#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The readings of one gauge, for one set of dimension values, folded into one bucket of one tier by one instance
    /// (a row of <c>analytics_samples</c>): last, minimum, maximum, sum, and count. A row of a <c>Shared</c> gauge carries
    /// the instance that sampled it; only one instance samples at a time, so merging such rows never double counts.
    /// Not thread-safe.
    /// </summary>
    public sealed class AnalyticsSampleRow
    {
        #region Public-Members

        /// <summary>
        /// Tier: 1, 15, 60, or 360 minutes.
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// The instance that sampled the readings.
        /// </summary>
        public string InstanceId
        {
            get => _InstanceId;
            set => _InstanceId = value ?? "";
        }

        /// <summary>
        /// The gauge's scope.
        /// </summary>
        public GaugeScopeEnum Scope { get; set; } = GaugeScopeEnum.Instance;

        /// <summary>
        /// Gauge name.
        /// </summary>
        public string Gauge
        {
            get => _Gauge;
            set => _Gauge = value ?? "";
        }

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
        /// Certificate name, or null.
        /// </summary>
        public string? Certificate { get; set; } = null;

        /// <summary>
        /// The last reading.
        /// </summary>
        public double Last { get; set; } = 0;

        /// <summary>
        /// The lowest reading.
        /// </summary>
        public double Min { get; set; } = 0;

        /// <summary>
        /// The highest reading.
        /// </summary>
        public double Max { get; set; } = 0;

        /// <summary>
        /// Sum of the readings.
        /// </summary>
        public double Sum { get; set; } = 0;

        /// <summary>
        /// Number of readings. Minimum 0.
        /// </summary>
        public long SampleCount { get; set; } = 0;

        #endregion

        #region Private-Members

        private string _InstanceId = "";
        private string _Gauge = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty row.
        /// </summary>
        public AnalyticsSampleRow()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The key of a gauge and its dimension values, used to find a reading's row.
        /// </summary>
        /// <param name="gauge">Gauge name.</param>
        /// <param name="listener">Listener, or null.</param>
        /// <param name="protocol">Protocol, or null.</param>
        /// <param name="endpoint">Endpoint, or null.</param>
        /// <param name="origin">Origin, or null.</param>
        /// <param name="certificate">Certificate, or null.</param>
        /// <returns>Key.</returns>
        public static string KeyOf(string gauge, string? listener, string? protocol, string? endpoint, string? origin, string? certificate)
        {
            return gauge + "\u001f" + listener + "\u001f" + protocol + "\u001f" + endpoint + "\u001f" + origin + "\u001f" + certificate;
        }

        /// <summary>
        /// The key of this row's gauge and dimension values.
        /// </summary>
        /// <returns>Key.</returns>
        public string RowKey()
        {
            return KeyOf(Gauge, Listener, Protocol, Endpoint, Origin, Certificate);
        }

        /// <summary>
        /// Fold one reading into the row.
        /// </summary>
        /// <param name="value">Reading.</param>
        public void Add(double value)
        {
            if (SampleCount == 0)
            {
                Min = value;
                Max = value;
            }
            else
            {
                if (value < Min) Min = value;
                if (value > Max) Max = value;
            }
            Last = value;
            Sum += value;
            SampleCount++;
        }

        /// <summary>
        /// Fold another row's readings into this one, as if they had been added here. The other row's last reading
        /// becomes the last when it is newer or this row has none; rows are merged oldest first.
        /// </summary>
        /// <param name="other">Row to merge.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is null.</exception>
        public void Merge(AnalyticsSampleRow other)
        {
            ArgumentNullException.ThrowIfNull(other);
            if (other.SampleCount == 0) return;
            if (SampleCount == 0)
            {
                Min = other.Min;
                Max = other.Max;
            }
            else
            {
                if (other.Min < Min) Min = other.Min;
                if (other.Max > Max) Max = other.Max;
            }
            Last = other.Last;
            Sum += other.Sum;
            SampleCount += other.SampleCount;
        }

        /// <summary>
        /// A copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public AnalyticsSampleRow Clone()
        {
            return new AnalyticsSampleRow
            {
                BucketMinutes = BucketMinutes,
                BucketStartUtc = BucketStartUtc,
                InstanceId = InstanceId,
                Scope = Scope,
                Gauge = Gauge,
                Listener = Listener,
                Protocol = Protocol,
                Endpoint = Endpoint,
                Origin = Origin,
                Certificate = Certificate,
                Last = Last,
                Min = Min,
                Max = Max,
                Sum = Sum,
                SampleCount = SampleCount
            };
        }

        #endregion
    }
}
