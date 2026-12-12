#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Classification rules of an HTTP record (ANALYTICS.md, Protocols, Status classes, and Response source).
    /// </summary>
    public static class AnalyticsClassifier
    {
        #region Private-Members

        private static readonly char[] _ProductEnd = new[] { '/', ' ', '(' };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Status class of an HTTP status: below 400 is success, 400 to 499 a client error, 500 and up a server error.
        /// </summary>
        /// <param name="statusCode">HTTP status.</param>
        /// <returns>Status class.</returns>
        public static StatusClassEnum StatusClass(int statusCode)
        {
            if (statusCode < 400) return StatusClassEnum.Success;
            if (statusCode < 500) return StatusClassEnum.ClientError;
            return StatusClassEnum.ServerError;
        }

        /// <summary>
        /// Status class of a <c>grpc-status</c> code, from the HTTP status <c>google.rpc.Code</c> maps it to: <c>OK</c>
        /// is a success; <c>CANCELLED</c>, <c>INVALID_ARGUMENT</c>, <c>NOT_FOUND</c>, <c>ALREADY_EXISTS</c>,
        /// <c>PERMISSION_DENIED</c>, <c>RESOURCE_EXHAUSTED</c>, <c>FAILED_PRECONDITION</c>, <c>ABORTED</c>,
        /// <c>OUT_OF_RANGE</c>, and <c>UNAUTHENTICATED</c> are client errors; every other code is a server error.
        /// </summary>
        /// <param name="grpcStatus">gRPC status code.</param>
        /// <returns>Status class.</returns>
        public static StatusClassEnum GrpcStatusClass(int grpcStatus)
        {
            switch (grpcStatus)
            {
                case 0: return StatusClassEnum.Success;
                case 1:
                case 3:
                case 5:
                case 6:
                case 7:
                case 8:
                case 9:
                case 10:
                case 11:
                case 16: return StatusClassEnum.ClientError;
                default: return StatusClassEnum.ServerError;
            }
        }

        /// <summary>
        /// Client HTTP version from the request's protocol string (<c>HTTP/1.1</c>, <c>HTTP/2</c>, <c>HTTP/3</c>).
        /// HTTP/1.0 and anything unknown count as HTTP/1.1.
        /// </summary>
        /// <param name="protocolVersion">Protocol string; may be null.</param>
        /// <returns>Version.</returns>
        public static ClientHttpVersionEnum ClientVersion(string? protocolVersion)
        {
            if (protocolVersion == null) return ClientHttpVersionEnum.Http11;
            if (protocolVersion.EndsWith("/2", StringComparison.Ordinal) || protocolVersion.EndsWith("/2.0", StringComparison.Ordinal)) return ClientHttpVersionEnum.Http2;
            if (protocolVersion.EndsWith("/3", StringComparison.Ordinal) || protocolVersion.EndsWith("/3.0", StringComparison.Ordinal)) return ClientHttpVersionEnum.Http3;
            return ClientHttpVersionEnum.Http11;
        }

        /// <summary>
        /// HTTP version of an origin response.
        /// </summary>
        /// <param name="version">Response version.</param>
        /// <returns>Version.</returns>
        public static ClientHttpVersionEnum OriginVersion(Version? version)
        {
            if (version == null) return ClientHttpVersionEnum.Http11;
            if (version.Major >= 3) return ClientHttpVersionEnum.Http3;
            if (version.Major == 2) return ClientHttpVersionEnum.Http2;
            return ClientHttpVersionEnum.Http11;
        }

        /// <summary>
        /// The record protocol of an HTTP request: <c>WebSocket</c>, <c>Sse</c>, or <c>Grpc</c> when it is one,
        /// otherwise the client HTTP version.
        /// </summary>
        /// <param name="client">Client HTTP version.</param>
        /// <param name="special">The special protocol, or null.</param>
        /// <returns>Protocol.</returns>
        public static AnalyticsProtocolEnum Protocol(ClientHttpVersionEnum client, AnalyticsProtocolEnum? special)
        {
            if (special.HasValue) return special.Value;
            switch (client)
            {
                case ClientHttpVersionEnum.Http2: return AnalyticsProtocolEnum.Http2;
                case ClientHttpVersionEnum.Http3: return AnalyticsProtocolEnum.Http3;
                default: return AnalyticsProtocolEnum.Http11;
            }
        }

        /// <summary>
        /// Whether a content type is gRPC (<c>application/grpc</c> or <c>application/grpc+*</c>).
        /// </summary>
        /// <param name="contentType">Content type; may be null.</param>
        /// <returns>True for gRPC.</returns>
        public static bool IsGrpc(string? contentType)
        {
            if (String.IsNullOrEmpty(contentType)) return false;
            if (!contentType.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase)) return false;
            if (contentType.Length == 16) return true;
            char next = contentType[16];
            return next == '+' || next == ';' || next == ' ';
        }

        /// <summary>
        /// The product token of a <c>User-Agent</c> header: the text before the first <c>/</c> or space, at most 64
        /// characters (<c>curl</c> from <c>curl/8.4.0</c>).
        /// </summary>
        /// <param name="userAgent">Header value; may be null.</param>
        /// <returns>Product token, or null when there is none.</returns>
        public static string? UserAgentProduct(string? userAgent)
        {
            if (String.IsNullOrWhiteSpace(userAgent)) return null;
            string trimmed = userAgent.Trim();
            int end = trimmed.IndexOfAny(_ProductEnd);
            if (end == 0) return null;
            if (end < 0) end = trimmed.Length;
            if (end > 64) end = 64;
            return trimmed.Substring(0, end);
        }

        /// <summary>
        /// Response source of a response Switchboard generated, from the policy label it was refused under
        /// (<see cref="TelemetryLabels.Policy"/>). A gateway exception and a refused content encoding have no source of
        /// their own in the contract: the exception counts as <c>NoOrigin</c>, the encoding as <c>Blocked</c>.
        /// </summary>
        /// <param name="policy">Policy label; may be null.</param>
        /// <returns>Source.</returns>
        public static ResponseSourceEnum SourceFromPolicy(string? policy)
        {
            switch (policy)
            {
                case TelemetryLabels.Policy.NoRoute:
                case TelemetryLabels.Policy.HostMismatch:
                case TelemetryLabels.Policy.PredicateMismatch:
                    return ResponseSourceEnum.NoRoute;
                case TelemetryLabels.Policy.IpFilter:
                    return ResponseSourceEnum.IpFilter;
                case TelemetryLabels.Policy.Maintenance:
                    return ResponseSourceEnum.Maintenance;
                case TelemetryLabels.Policy.Http10Blocked:
                case TelemetryLabels.Policy.UpgradeUnsupported:
                case TelemetryLabels.Policy.BadContentEncoding:
                    return ResponseSourceEnum.Blocked;
                case TelemetryLabels.Policy.CorsPreflightRejected:
                    return ResponseSourceEnum.Cors;
                case TelemetryLabels.Policy.Auth:
                    return ResponseSourceEnum.AuthFailed;
                case TelemetryLabels.Policy.RateLimit:
                case TelemetryLabels.Policy.OriginCapacity:
                    return ResponseSourceEnum.RateLimited;
                case TelemetryLabels.Policy.BodyTooLarge:
                    return ResponseSourceEnum.TooLarge;
                case TelemetryLabels.Policy.Timeout:
                case TelemetryLabels.Policy.HookTimeout:
                    return ResponseSourceEnum.Timeout;
                case TelemetryLabels.Policy.HookRespond:
                case TelemetryLabels.Policy.RequestBodyRejected:
                    return ResponseSourceEnum.Hook;
                case TelemetryLabels.Policy.NotCached:
                    return ResponseSourceEnum.Cache;
                default:
                    return ResponseSourceEnum.NoOrigin;
            }
        }

        #endregion
    }
}
