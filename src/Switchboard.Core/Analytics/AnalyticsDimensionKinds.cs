#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// Kinds of dimension counts kept in <c>analytics_dimension_counts</c>: values that are not part of the series key
    /// but can be grouped by, counted per listener and endpoint. Per bucket, listener, and endpoint at most
    /// <see cref="Cap"/> values are kept; the rest are counted under <c>(other)</c> (ANALYTICS.md,
    /// <c>GET /analytics/breakdown</c>).
    /// </summary>
    public static class AnalyticsDimensionKinds
    {
        #region Public-Members

        /// <summary>
        /// The <c>grpc-status</c> of a gRPC call, from the response trailers (or the headers of a Trailers-Only
        /// response, Switchboard's own errors included). The value is the status name, for example <c>OK</c> or
        /// <c>UNAVAILABLE</c>.
        /// </summary>
        public const string GrpcStatus = "GrpcStatus";

        /// <summary>
        /// The HTTP status code sent to the client, for example <c>200</c>.
        /// </summary>
        public const string StatusCode = "StatusCode";

        /// <summary>
        /// The <c>Host</c> header (or <c>:authority</c>) without the port, lowercase. Counted with a bounded sketch.
        /// </summary>
        public const string Host = "Host";

        /// <summary>
        /// The resolved client address. Personal data: counted only while <c>Analytics.CaptureClients</c> is on.
        /// </summary>
        public const string ClientIp = "ClientIp";

        /// <summary>
        /// The product token of the <c>User-Agent</c> header (<c>curl</c> from <c>curl/8.4.0</c>). Counted only while
        /// <c>Analytics.CaptureClients</c> is on.
        /// </summary>
        public const string UserAgent = "UserAgent";

        /// <summary>
        /// The name of the credential or API key that authenticated the request. Counted only while
        /// <c>Analytics.CaptureClients</c> is on.
        /// </summary>
        public const string Credential = "Credential";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Most values of a kind kept per bucket, listener, and endpoint: 64 status codes, 17 gRPC status values, 32
        /// hosts or client values.
        /// </summary>
        /// <param name="kind">Dimension kind.</param>
        /// <returns>Cap.</returns>
        public static int Cap(string? kind)
        {
            if (String.Equals(kind, StatusCode, StringComparison.Ordinal)) return 64;
            if (String.Equals(kind, GrpcStatus, StringComparison.Ordinal)) return 17;
            return 32;
        }

        /// <summary>
        /// Whether a kind is a client identity (personal data, governed by <c>Analytics.CaptureClients</c>).
        /// </summary>
        /// <param name="kind">Dimension kind.</param>
        /// <returns>True for <see cref="ClientIp"/>, <see cref="UserAgent"/>, and <see cref="Credential"/>.</returns>
        public static bool IsClient(string? kind)
        {
            return String.Equals(kind, ClientIp, StringComparison.Ordinal)
                || String.Equals(kind, UserAgent, StringComparison.Ordinal)
                || String.Equals(kind, Credential, StringComparison.Ordinal);
        }

        #endregion
    }
}
