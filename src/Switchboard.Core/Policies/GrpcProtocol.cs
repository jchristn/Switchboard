#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Text;

    /// <summary>
    /// gRPC helpers: recognizing gRPC requests and responses, mapping the HTTP status of a response Switchboard
    /// generates to a gRPC status code, and encoding <c>grpc-message</c>. gRPC clients read the call result from
    /// <c>grpc-status</c> and ignore the HTTP status, so a gateway error on a gRPC call is sent as HTTP 200 with
    /// <c>grpc-status</c> and <c>grpc-message</c> in the response headers (a "Trailers-Only" response).
    /// Stateless and thread-safe.
    /// </summary>
    public static class GrpcProtocol
    {
        #region Public-Members

        /// <summary>
        /// Content type of a gRPC Trailers-Only error response.
        /// </summary>
        public const string ContentType = "application/grpc";

        /// <summary>
        /// gRPC status OK (0).
        /// </summary>
        public const int StatusOk = 0;

        /// <summary>
        /// gRPC status UNKNOWN (2).
        /// </summary>
        public const int StatusUnknown = 2;

        /// <summary>
        /// gRPC status PERMISSION_DENIED (7).
        /// </summary>
        public const int StatusPermissionDenied = 7;

        /// <summary>
        /// gRPC status RESOURCE_EXHAUSTED (8), which gRPC servers return for a message larger than they accept.
        /// </summary>
        public const int StatusResourceExhausted = 8;

        /// <summary>
        /// gRPC status UNIMPLEMENTED (12).
        /// </summary>
        public const int StatusUnimplemented = 12;

        /// <summary>
        /// gRPC status INTERNAL (13).
        /// </summary>
        public const int StatusInternal = 13;

        /// <summary>
        /// gRPC status UNAVAILABLE (14).
        /// </summary>
        public const int StatusUnavailable = 14;

        /// <summary>
        /// gRPC status UNAUTHENTICATED (16).
        /// </summary>
        public const int StatusUnauthenticated = 16;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a content type is gRPC (<c>application/grpc</c>, or <c>application/grpc+proto</c> and similar).
        /// gRPC-Web (<c>application/grpc-web</c>) is not gRPC for this purpose.
        /// </summary>
        /// <param name="contentType">Content type; may be null.</param>
        /// <returns>True for gRPC.</returns>
        public static bool IsGrpcContentType(string? contentType)
        {
            if (String.IsNullOrEmpty(contentType)) return false;
            int semi = contentType.IndexOf(';');
            string media = (semi < 0 ? contentType : contentType.Substring(0, semi)).Trim();
            return media.Equals("application/grpc", StringComparison.OrdinalIgnoreCase)
                || media.StartsWith("application/grpc+", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The gRPC status for an HTTP status, following the gRPC HTTP-to-gRPC mapping: 400 INTERNAL, 401
        /// UNAUTHENTICATED, 403 PERMISSION_DENIED, 404 UNIMPLEMENTED, 429/502/503/504 UNAVAILABLE, anything else UNKNOWN.
        /// </summary>
        /// <param name="httpStatus">HTTP status.</param>
        /// <returns>gRPC status code.</returns>
        public static int FromHttpStatus(int httpStatus)
        {
            switch (httpStatus)
            {
                case 400: return StatusInternal;
                case 401: return StatusUnauthenticated;
                case 403: return StatusPermissionDenied;
                case 404: return StatusUnimplemented;
                case 429:
                case 502:
                case 503:
                case 504: return StatusUnavailable;
                default: return StatusUnknown;
            }
        }

        /// <summary>
        /// Percent-encode a <c>grpc-message</c> value as the gRPC wire format requires: UTF-8 bytes outside
        /// printable ASCII (0x20-0x7E), and '%', become <c>%XX</c>.
        /// </summary>
        /// <param name="message">Message; may be null.</param>
        /// <returns>Encoded message; empty for null.</returns>
        public static string EncodeMessage(string? message)
        {
            if (String.IsNullOrEmpty(message)) return String.Empty;
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            StringBuilder sb = new StringBuilder(bytes.Length);
            foreach (byte b in bytes)
            {
                if (b >= 0x20 && b <= 0x7E && b != (byte)'%') sb.Append((char)b);
                else sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }

        #endregion
    }
}
