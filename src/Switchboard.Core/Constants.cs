using System;

namespace Switchboard.Core
{
    /// <summary>
    /// Constants.
    /// </summary>
    public static class Constants
    {
        #region Versioning

        /// <summary>
        /// Current software version.
        /// </summary>
        public const string SoftwareVersion = "7.0.0";

        /// <summary>
        /// Liveness route on the gateway listener: <c>GET</c> or <c>HEAD</c> answers <c>200</c> from Switchboard itself
        /// (never an origin) whatever the management API and endpoint settings are. For container and orchestrator
        /// health checks.
        /// </summary>
        public const string LivenessPath = "/_sb/health";

        /// <summary>
        /// Readiness route on every HTTP listener and on the management listener: <c>GET</c> or <c>HEAD</c> answers
        /// <c>200</c> when the instance should receive traffic, and <c>503</c> while it is starting, drained
        /// (<c>POST /instance/drain</c>), or shutting down. Answered by Switchboard itself, never an origin. For load
        /// balancers and Kubernetes readiness probes; container health checks keep using <see cref="LivenessPath"/>.
        /// </summary>
        public const string ReadinessPath = "/_sb/ready";

        /// <summary>
        /// Environment variable naming a file to write the liveness URL (scheme, local address, port, and
        /// <see cref="LivenessPath"/>) to at startup. The Docker image sets it so its HEALTHCHECK probes the
        /// configured port and scheme.
        /// </summary>
        public const string HealthcheckFileVariable = "SWITCHBOARD_HEALTHCHECK_FILE";

        #endregion

        #region Bodies

        /// <summary>
        /// Largest request or response body, in bytes, that the gateway holds in memory (1 MiB). A request body that
        /// declares a larger Content-Length, and an origin response whose Content-Length is larger (or larger than the
        /// endpoint's <c>Cache.MaxEntryBytes</c> when the response may be cached), is relayed as it arrives instead,
        /// keeping its Content-Length. Chunked and gRPC bodies are always relayed as they arrive.
        /// </summary>
        public const int BufferedBodyLimit = 1048576;

        #endregion

        #region History-Cleanup

        /// <summary>
        /// Most rows one history cleanup statement deletes (request history, TCP session history, and management
        /// history retention and the request history <c>MaxRecords</c> trim). Larger deletes run as several statements,
        /// each its own short transaction, so the history writers are never blocked for long.
        /// </summary>
        public const int HistoryDeleteChunkSize = 5000;

        /// <summary>
        /// Pause, in milliseconds, between two history cleanup statements, so queued history writes run in between.
        /// </summary>
        public const int HistoryDeletePauseMs = 25;

        #endregion

        #region Logo

        /// <summary>
        /// Logo.
        /// See patorjk.com font Small.
        /// </summary>
        public static string Logo = @"
            _ _      _    _                      _ 
  ____ __ _(_) |_ __| |_ | |__  ___  __ _ _ _ __| |
 (_-< V  V / |  _/ _| ' \| '_ \/ _ \/ _` | '_/ _` |
 /__/\_/\_/|_|\__\__|_||_|_.__/\___/\__,_|_| \__,_|
                                                    ";

        #endregion

        #region Settings

        /// <summary>
        /// Settings file.
        /// </summary>
        public static string SettingsFile = "./sb.json";

        #endregion

        #region Default-Homepage

        /// <summary>
        /// Default HTML homepage.
        /// </summary>
        public static string HtmlHomepage =
            @"<html>" + Environment.NewLine +
            @"  <head>" + Environment.NewLine +
            @"    <title>Switchboard Server</title>" + Environment.NewLine +
            @"    <link rel='icon' type='image/x-icon' href='favicon.ico'>" + Environment.NewLine +
            @"    <style>" + Environment.NewLine +
            @"        pre {" + Environment.NewLine +
            @"          background-color: #f5f5f5;" + Environment.NewLine +
            @"          padding: 10px;" + Environment.NewLine +
            @"        }" + Environment.NewLine +
            @"     </style>" + Environment.NewLine +
            @"  </head>" + Environment.NewLine +
            @"  <body>" + Environment.NewLine +
            @"    <div>" + Environment.NewLine +
            @"      <pre>" + Environment.NewLine +
            Logo + Environment.NewLine +
            @"      </pre>" + Environment.NewLine +
            @"    </div>" + Environment.NewLine +
            @"    <div style='font-family: Arial, sans-serif;'>" + Environment.NewLine +
            @"      <h3>Your node is operational</h2>" + Environment.NewLine +
            @"      <p>Congratulations, your node is operational.  Please refer to the documentation for use.</p>" + Environment.NewLine +
            @"    <div>" + Environment.NewLine +
            @"  </body>" + Environment.NewLine +
            @"</html>" + Environment.NewLine;

        #endregion

        #region Logging

        /// <summary>
        /// Log filename.
        /// </summary>
        public static string LogFilename = "./switchboard.log";

        /// <summary>
        /// Log directory.
        /// </summary>
        public static string LogDirectory = "./logs/";

        #endregion

        #region Content-Types

        /// <summary>
        /// Binary content type.
        /// </summary>
        public static string BinaryContentType = "application/octet-stream";

        /// <summary>
        /// JSON content type.
        /// </summary>
        public static string JsonContentType = "application/json";

        /// <summary>
        /// HTML content type.
        /// </summary>
        public static string HtmlContentType = "text/html";

        /// <summary>
        /// PNG content type.
        /// </summary>
        public static string PngContentType = "image/png";

        /// <summary>
        /// Text content type.
        /// </summary>
        public static string TextContentType = "text/plain";

        /// <summary>
        /// Favicon filename.
        /// </summary>
        public static string FaviconFilename = "assets/favicon.png";

        /// <summary>
        /// Favicon content type.
        /// </summary>
        public static string FaviconContentType = "image/png";

        /// <summary>
        /// Default GUID.
        /// </summary>
        public static string DefaultGUID = default(Guid).ToString();

        #endregion

        #region Default-Administrator

        /// <summary>
        /// Username of the administrator created on first startup.
        /// </summary>
        public static string DefaultAdminUsername = "admin";

        /// <summary>
        /// Email address of the administrator created on first startup.
        /// </summary>
        public static string DefaultAdminEmail = "admin@switchboard";

        /// <summary>
        /// Password of the administrator created on first startup. Change it before exposing Switchboard; the
        /// server logs a warning at startup while the administrator still has this password.
        /// </summary>
        public static string DefaultAdminPassword = "password";

        /// <summary>
        /// Bearer token of the credential created for the administrator on first startup.
        /// </summary>
        public static string DefaultAdminToken = "sbadmin";

        #endregion

        #region Headers

        /// <summary>
        /// Authorization header.
        /// </summary>
        public static string AuthorizationHeader = "Authorization";

        /// <summary>
        /// Forwarded for header, generally x-forwarded-for.
        /// </summary>
        public static string ForwardedForHeader = "x-forwarded-for";

        /// <summary>
        /// Request ID header, generally x-request-id.
        /// </summary>
        public static string RequestIdHeader = "x-sb-request-id";

        /// <summary>
        /// Authentication context header.
        /// </summary>
        public static string AuthContextHeader = "x-sb-auth-context";

        /// <summary>
        /// Origin server ID header.
        /// </summary>
        public static string OriginServerHeader = "x-sb-origin-id";

        /// <summary>
        /// Response cache result header (HIT, MISS, REVALIDATED, BYPASS), sent on endpoints with caching enabled.
        /// </summary>
        public static string CacheStatusHeader = "X-Cache";

        #endregion
    }
}
