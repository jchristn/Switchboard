#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// The key of a named counter (ANALYTICS.md, Counters) or of a dimension count: the name (a counter name from
    /// <see cref="AnalyticsCounterNames"/>, or a dimension kind from <see cref="AnalyticsDimensionKinds"/>), the
    /// dimensions that apply (null otherwise), and for a dimension count the counted value.
    /// </summary>
    public readonly struct AnalyticsCounterKey : IEquatable<AnalyticsCounterKey>
    {
        #region Public-Members

        /// <summary>
        /// Counter name or dimension kind.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Listener identifier, or null.
        /// </summary>
        public string? Listener { get; }

        /// <summary>
        /// HTTP endpoint identifier, or null.
        /// </summary>
        public string? Endpoint { get; }

        /// <summary>
        /// TCP endpoint identifier, or null.
        /// </summary>
        public string? TcpEndpoint { get; }

        /// <summary>
        /// Origin identifier, or null.
        /// </summary>
        public string? Origin { get; }

        /// <summary>
        /// Counted value of a dimension count (for example a gRPC status); null for a counter.
        /// </summary>
        public string? Value { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Counter name or dimension kind.</param>
        /// <param name="listener">Listener identifier, or null.</param>
        /// <param name="endpoint">HTTP endpoint identifier, or null.</param>
        /// <param name="tcpEndpoint">TCP endpoint identifier, or null.</param>
        /// <param name="origin">Origin identifier, or null.</param>
        /// <param name="value">Counted value, or null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is null.</exception>
        public AnalyticsCounterKey(string name, string? listener, string? endpoint, string? tcpEndpoint, string? origin, string? value = null)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Listener = listener;
            Endpoint = endpoint;
            TcpEndpoint = tcpEndpoint;
            Origin = origin;
            Value = value;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The key with its endpoint, TCP endpoint, and origin folded into <see cref="AnalyticsSeriesKey.Other"/>.
        /// </summary>
        /// <returns>Folded key.</returns>
        public AnalyticsCounterKey Fold()
        {
            return new AnalyticsCounterKey(
                Name,
                Listener,
                Endpoint != null ? AnalyticsSeriesKey.Other : null,
                TcpEndpoint != null ? AnalyticsSeriesKey.Other : null,
                Origin != null ? AnalyticsSeriesKey.Other : null,
                Value);
        }

        /// <inheritdoc />
        public bool Equals(AnalyticsCounterKey other)
        {
            return String.Equals(Name, other.Name, StringComparison.Ordinal)
                && String.Equals(Listener, other.Listener, StringComparison.Ordinal)
                && String.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal)
                && String.Equals(TcpEndpoint, other.TcpEndpoint, StringComparison.Ordinal)
                && String.Equals(Origin, other.Origin, StringComparison.Ordinal)
                && String.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return obj is AnalyticsCounterKey other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            hash.Add(Name ?? "", StringComparer.Ordinal);
            hash.Add(Listener ?? "", StringComparer.Ordinal);
            hash.Add(Endpoint ?? "", StringComparer.Ordinal);
            hash.Add(TcpEndpoint ?? "", StringComparer.Ordinal);
            hash.Add(Origin ?? "", StringComparer.Ordinal);
            hash.Add(Value ?? "", StringComparer.Ordinal);
            return hash.ToHashCode();
        }

        #endregion
    }
}
