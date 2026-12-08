#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The key of a connection setup histogram (ANALYTICS.md, Connection setup): the setup kind and that kind's
    /// dimensions. Fields a kind does not use are null.
    /// <list type="bullet">
    /// <item><c>ClientTls</c>: listener, TLS version, cipher suite.</item>
    /// <item><c>ClientFirstRequest</c>: listener, protocol (client HTTP version).</item>
    /// <item><c>OriginPoolWait</c>, <c>OriginTls</c>: origin, protocol (origin protocol).</item>
    /// <item><c>OriginDns</c>, <c>OriginConnect</c>: origin.</item>
    /// <item><c>TcpOriginConnect</c>: listener, TCP endpoint, origin, protocol (<c>Tcp</c> or <c>TcpProxyV2</c>).</item>
    /// </list>
    /// </summary>
    public readonly struct AnalyticsSetupKey : IEquatable<AnalyticsSetupKey>
    {
        #region Public-Members

        /// <summary>
        /// Setup kind.
        /// </summary>
        public LatencyKindEnum Kind { get; }

        /// <summary>
        /// Listener identifier, or null.
        /// </summary>
        public string? Listener { get; }

        /// <summary>
        /// TCP endpoint identifier, or null.
        /// </summary>
        public string? TcpEndpoint { get; }

        /// <summary>
        /// Origin identifier (a DNS instance rolls up to its origin), or null.
        /// </summary>
        public string? Origin { get; }

        /// <summary>
        /// Protocol value of the kind (an HTTP version or a TCP protocol name), or null.
        /// </summary>
        public string? Protocol { get; }

        /// <summary>
        /// Client TLS version, or null.
        /// </summary>
        public string? TlsVersion { get; }

        /// <summary>
        /// Client TLS cipher suite, or null.
        /// </summary>
        public string? CipherSuite { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="kind">Setup kind.</param>
        /// <param name="listener">Listener identifier, or null.</param>
        /// <param name="tcpEndpoint">TCP endpoint identifier, or null.</param>
        /// <param name="origin">Origin identifier, or null.</param>
        /// <param name="protocol">Protocol value, or null.</param>
        /// <param name="tlsVersion">TLS version, or null.</param>
        /// <param name="cipherSuite">Cipher suite, or null.</param>
        public AnalyticsSetupKey(LatencyKindEnum kind, string? listener, string? tcpEndpoint, string? origin, string? protocol, string? tlsVersion, string? cipherSuite)
        {
            Kind = kind;
            Listener = listener;
            TcpEndpoint = tcpEndpoint;
            Origin = origin;
            Protocol = protocol;
            TlsVersion = tlsVersion;
            CipherSuite = cipherSuite;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The key with its TCP endpoint and origin folded into <see cref="AnalyticsSeriesKey.Other"/>.
        /// </summary>
        /// <returns>Folded key.</returns>
        public AnalyticsSetupKey Fold()
        {
            return new AnalyticsSetupKey(
                Kind,
                Listener,
                TcpEndpoint != null ? AnalyticsSeriesKey.Other : null,
                Origin != null ? AnalyticsSeriesKey.Other : null,
                Protocol,
                TlsVersion,
                CipherSuite);
        }

        /// <inheritdoc />
        public bool Equals(AnalyticsSetupKey other)
        {
            return Kind == other.Kind
                && String.Equals(Listener, other.Listener, StringComparison.Ordinal)
                && String.Equals(TcpEndpoint, other.TcpEndpoint, StringComparison.Ordinal)
                && String.Equals(Origin, other.Origin, StringComparison.Ordinal)
                && String.Equals(Protocol, other.Protocol, StringComparison.Ordinal)
                && String.Equals(TlsVersion, other.TlsVersion, StringComparison.Ordinal)
                && String.Equals(CipherSuite, other.CipherSuite, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return obj is AnalyticsSetupKey other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            hash.Add((int)Kind);
            hash.Add(Listener ?? "", StringComparer.Ordinal);
            hash.Add(TcpEndpoint ?? "", StringComparer.Ordinal);
            hash.Add(Origin ?? "", StringComparer.Ordinal);
            hash.Add(Protocol ?? "", StringComparer.Ordinal);
            hash.Add(TlsVersion ?? "", StringComparer.Ordinal);
            hash.Add(CipherSuite ?? "", StringComparer.Ordinal);
            return hash.ToHashCode();
        }

        #endregion
    }
}
