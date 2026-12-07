#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Net;
    using System.Net.Http;

    /// <summary>
    /// Chooses the HTTP version and version policy for a request to an origin from its
    /// <see cref="OriginConnectionSettings.Protocol"/> setting, the origin's scheme, and the client's version.
    /// </summary>
    public static class OriginProtocolSelector
    {
        #region Public-Methods

        /// <summary>
        /// Select the version and policy for one origin request.
        /// </summary>
        /// <param name="settings">Origin connection settings; null means HTTP/1.1.</param>
        /// <param name="secure">True when the origin URL is https.</param>
        /// <param name="clientProtocolVersion">The client's protocol, for example "HTTP/2"; may be null.</param>
        /// <returns>The version to request and the policy that governs fallback.</returns>
        public static (Version Version, HttpVersionPolicy Policy) Select(OriginConnectionSettings? settings, bool secure, string? clientProtocolVersion)
        {
            OriginProtocolEnum protocol = settings?.Protocol ?? OriginProtocolEnum.Http11;
            bool fallback = settings?.ProtocolFallback ?? true;
            HttpVersionPolicy tlsPolicy = fallback ? HttpVersionPolicy.RequestVersionOrLower : HttpVersionPolicy.RequestVersionExact;

            switch (protocol)
            {
                case OriginProtocolEnum.Http2:
                    // Cleartext HTTP/2 (h2c) needs prior knowledge: there is no ALPN to negotiate with.
                    return secure ? (HttpVersion.Version20, tlsPolicy) : (HttpVersion.Version20, HttpVersionPolicy.RequestVersionExact);
                case OriginProtocolEnum.Http3:
                    return (HttpVersion.Version30, tlsPolicy);
                case OriginProtocolEnum.MatchClient:
                    if (!secure) return (HttpVersion.Version11, HttpVersionPolicy.RequestVersionOrLower);
                    Version client = ParseClientVersion(clientProtocolVersion);
                    return (client, client == HttpVersion.Version11 ? HttpVersionPolicy.RequestVersionOrLower : tlsPolicy);
                default:
                    return (HttpVersion.Version11, HttpVersionPolicy.RequestVersionOrLower);
            }
        }

        /// <summary>
        /// Map a protocol string such as "HTTP/2", "HTTP/2.0", "HTTP/3", or "HTTP/1.0" to a request version.
        /// HTTP/1.0 and anything unrecognized map to HTTP/1.1.
        /// </summary>
        /// <param name="clientProtocolVersion">Protocol string; may be null.</param>
        /// <returns>HTTP/1.1, HTTP/2, or HTTP/3.</returns>
        public static Version ParseClientVersion(string? clientProtocolVersion)
        {
            string v = (clientProtocolVersion ?? "").Trim().ToUpperInvariant();
            if (v.StartsWith("HTTP/", StringComparison.Ordinal)) v = v.Substring(5);
            if (v == "2" || v == "2.0") return HttpVersion.Version20;
            if (v == "3" || v == "3.0") return HttpVersion.Version30;
            return HttpVersion.Version11;
        }

        /// <summary>
        /// Label for a negotiated version, as used in metrics: "1.0", "1.1", "2", or "3".
        /// </summary>
        /// <param name="version">Version; may be null.</param>
        /// <returns>The label, or "unknown".</returns>
        public static string Label(Version? version)
        {
            if (version == null) return "unknown";
            if (version.Major >= 2) return version.Major.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return version.Major + "." + version.Minor;
        }

        #endregion
    }
}
