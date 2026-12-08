#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// The key of an <see cref="AnalyticsOpenTracker"/> cell: a listener and one more dimension value (a protocol name,
    /// an endpoint, or a TCP endpoint). Compared by value, ordinal.
    /// </summary>
    public readonly struct AnalyticsOpenKey : IEquatable<AnalyticsOpenKey>
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string Listener { get; }

        /// <summary>
        /// The second dimension's value.
        /// </summary>
        public string Dimension { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Null values are kept as empty strings.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="dimension">Second dimension's value.</param>
        public AnalyticsOpenKey(string? listener, string? dimension)
        {
            Listener = listener ?? "";
            Dimension = dimension ?? "";
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public bool Equals(AnalyticsOpenKey other)
        {
            return String.Equals(Listener, other.Listener, StringComparison.Ordinal)
                && String.Equals(Dimension, other.Dimension, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return obj is AnalyticsOpenKey other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return HashCode.Combine(StringComparer.Ordinal.GetHashCode(Listener ?? ""), StringComparer.Ordinal.GetHashCode(Dimension ?? ""));
        }

        #endregion
    }
}
