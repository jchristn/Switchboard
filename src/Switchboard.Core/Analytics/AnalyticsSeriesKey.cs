#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The series key of a request or connection record (ANALYTICS.md, What is recorded): listener, protocol, client
    /// HTTP version, endpoint, TCP endpoint, origin, origin protocol, status class, status code, response source, and
    /// close reason. The instance is not part of the in-memory key; it is added when the series is stored. A null field
    /// does not apply to the record. Equality is ordinal; building and comparing a key allocates nothing.
    /// </summary>
    public readonly struct AnalyticsSeriesKey : IEquatable<AnalyticsSeriesKey>
    {
        #region Public-Members

        /// <summary>
        /// The value grouped under when a series is folded past <c>Analytics.MaxSeries</c>.
        /// </summary>
        public const string Other = "(other)";

        /// <summary>
        /// The value of an endpoint, TCP endpoint, or origin when none matched or none was reached.
        /// </summary>
        public const string None = "(none)";

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string Listener { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// Client HTTP version; null for TCP.
        /// </summary>
        public ClientHttpVersionEnum? ClientHttpVersion { get; }

        /// <summary>
        /// HTTP endpoint identifier, <see cref="None"/> when no endpoint matched; null for TCP.
        /// </summary>
        public string? Endpoint { get; }

        /// <summary>
        /// TCP endpoint identifier, <see cref="None"/> when the listener has none; null for HTTP.
        /// </summary>
        public string? TcpEndpoint { get; }

        /// <summary>
        /// Origin identifier (a DNS instance rolls up to its origin), <see cref="None"/> when no origin was reached.
        /// </summary>
        public string? Origin { get; }

        /// <summary>
        /// Protocol the origin answered with; null when no origin answered, and for TCP.
        /// </summary>
        public ClientHttpVersionEnum? OriginProtocol { get; }

        /// <summary>
        /// Status class.
        /// </summary>
        public StatusClassEnum StatusClass { get; }

        /// <summary>
        /// HTTP status sent to the client; 0 for TCP.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Response source; null for TCP.
        /// </summary>
        public ResponseSourceEnum? Source { get; }

        /// <summary>
        /// TCP close reason; null for HTTP.
        /// </summary>
        public TcpCloseReasonEnum? CloseReason { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="listener">Listener identifier; null is stored as <see cref="None"/>.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="clientHttpVersion">Client HTTP version, or null.</param>
        /// <param name="endpoint">HTTP endpoint identifier, or null.</param>
        /// <param name="tcpEndpoint">TCP endpoint identifier, or null.</param>
        /// <param name="origin">Origin identifier, or null.</param>
        /// <param name="originProtocol">Origin protocol, or null.</param>
        /// <param name="statusClass">Status class.</param>
        /// <param name="statusCode">HTTP status, or 0.</param>
        /// <param name="source">Response source, or null.</param>
        /// <param name="closeReason">TCP close reason, or null.</param>
        public AnalyticsSeriesKey(
            string? listener,
            AnalyticsProtocolEnum protocol,
            ClientHttpVersionEnum? clientHttpVersion,
            string? endpoint,
            string? tcpEndpoint,
            string? origin,
            ClientHttpVersionEnum? originProtocol,
            StatusClassEnum statusClass,
            int statusCode,
            ResponseSourceEnum? source,
            TcpCloseReasonEnum? closeReason)
        {
            Listener = listener ?? None;
            Protocol = protocol;
            ClientHttpVersion = clientHttpVersion;
            Endpoint = endpoint;
            TcpEndpoint = tcpEndpoint;
            Origin = origin;
            OriginProtocol = originProtocol;
            StatusClass = statusClass;
            StatusCode = statusCode;
            Source = source;
            CloseReason = closeReason;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The key with its endpoint, TCP endpoint, and origin folded into <see cref="Other"/> (the fields that are null
        /// stay null), used past <c>Analytics.MaxSeries</c>.
        /// </summary>
        /// <returns>Folded key.</returns>
        public AnalyticsSeriesKey Fold()
        {
            return new AnalyticsSeriesKey(
                Listener,
                Protocol,
                ClientHttpVersion,
                Endpoint != null ? Other : null,
                TcpEndpoint != null ? Other : null,
                Origin != null ? Other : null,
                OriginProtocol,
                StatusClass,
                StatusCode,
                Source,
                CloseReason);
        }

        /// <inheritdoc />
        public bool Equals(AnalyticsSeriesKey other)
        {
            return Protocol == other.Protocol
                && StatusCode == other.StatusCode
                && StatusClass == other.StatusClass
                && ClientHttpVersion == other.ClientHttpVersion
                && OriginProtocol == other.OriginProtocol
                && Source == other.Source
                && CloseReason == other.CloseReason
                && String.Equals(Listener, other.Listener, StringComparison.Ordinal)
                && String.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal)
                && String.Equals(TcpEndpoint, other.TcpEndpoint, StringComparison.Ordinal)
                && String.Equals(Origin, other.Origin, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return obj is AnalyticsSeriesKey other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            hash.Add(Listener, StringComparer.Ordinal);
            hash.Add((int)Protocol);
            hash.Add(ClientHttpVersion.HasValue ? (int)ClientHttpVersion.Value : -1);
            hash.Add(Endpoint ?? "", StringComparer.Ordinal);
            hash.Add(TcpEndpoint ?? "", StringComparer.Ordinal);
            hash.Add(Origin ?? "", StringComparer.Ordinal);
            hash.Add(OriginProtocol.HasValue ? (int)OriginProtocol.Value : -1);
            hash.Add((int)StatusClass);
            hash.Add(StatusCode);
            hash.Add(Source.HasValue ? (int)Source.Value : -1);
            hash.Add(CloseReason.HasValue ? (int)CloseReason.Value : -1);
            return hash.ToHashCode();
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Listener + "/" + Protocol + "/" + (Endpoint ?? TcpEndpoint ?? "-") + "/" + (Origin ?? "-") + "/" + StatusClass + "/" + StatusCode
                + "/" + (Source.HasValue ? Source.Value.ToString() : CloseReason.HasValue ? CloseReason.Value.ToString() : "-");
        }

        #endregion
    }
}
