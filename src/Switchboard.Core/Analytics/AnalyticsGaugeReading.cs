#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// One reading of a gauge at a sample (ANALYTICS.md, Gauges): the gauge, the values of its dimensions (null for a
    /// dimension the gauge does not have), and the value. Not thread-safe.
    /// </summary>
    public sealed class AnalyticsGaugeReading
    {
        #region Public-Members

        /// <summary>
        /// Gauge name (<see cref="AnalyticsGaugeNames"/>).
        /// </summary>
        public string Gauge { get; }

        /// <summary>
        /// Listener identifier, or null.
        /// </summary>
        public string? Listener { get; }

        /// <summary>
        /// Protocol name, or null.
        /// </summary>
        public string? Protocol { get; }

        /// <summary>
        /// Endpoint identifier, or null.
        /// </summary>
        public string? Endpoint { get; }

        /// <summary>
        /// Origin identifier, or null.
        /// </summary>
        public string? Origin { get; }

        /// <summary>
        /// Certificate name (its first DNS name), or null.
        /// </summary>
        public string? Certificate { get; }

        /// <summary>
        /// The reading.
        /// </summary>
        public double Value { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="gauge">Gauge name.</param>
        /// <param name="value">Reading.</param>
        /// <param name="listener">Listener identifier, or null.</param>
        /// <param name="protocol">Protocol name, or null.</param>
        /// <param name="endpoint">Endpoint identifier, or null.</param>
        /// <param name="origin">Origin identifier, or null.</param>
        /// <param name="certificate">Certificate name, or null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="gauge"/> is null.</exception>
        public AnalyticsGaugeReading(string gauge, double value, string? listener = null, string? protocol = null, string? endpoint = null, string? origin = null, string? certificate = null)
        {
            Gauge = gauge ?? throw new ArgumentNullException(nameof(gauge));
            Value = value;
            Listener = listener;
            Protocol = protocol;
            Endpoint = endpoint;
            Origin = origin;
            Certificate = certificate;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The key of the reading's sample row: the gauge and its dimension values.
        /// </summary>
        /// <returns>Key.</returns>
        public string RowKey()
        {
            return AnalyticsSampleRow.KeyOf(Gauge, Listener, Protocol, Endpoint, Origin, Certificate);
        }

        #endregion
    }
}
