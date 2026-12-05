#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Cross-origin resource sharing (CORS) policy. Switchboard answers CORS preflight requests from this
    /// policy and adds <c>Access-Control-Allow-Origin</c> (and related headers) to actual responses for
    /// permitted origins. When CORS is disabled, Switchboard adds no CORS headers at all and browsers apply
    /// the same-origin policy. An endpoint without its own policy uses the global default in
    /// <c>SwitchboardSettings.Cors</c>.
    /// </summary>
    public class CorsPolicy
    {
        #region Public-Members

        /// <summary>
        /// True to emit CORS headers. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Permitted origins, for example <c>https://app.example.com</c>. <c>*</c> permits any origin.
        /// A leading wildcard such as <c>https://*.example.com</c> permits any subdomain. Comparison is
        /// case-insensitive. Default is empty (no origin permitted).
        /// </summary>
        public List<string> AllowedOrigins
        {
            get => _AllowedOrigins;
            set => _AllowedOrigins = value ?? new List<string>();
        }

        /// <summary>
        /// Methods permitted in preflight responses. <c>*</c> permits any method. Default is GET, HEAD,
        /// POST, PUT, PATCH, DELETE, and OPTIONS.
        /// </summary>
        public List<string> AllowedMethods
        {
            get => _AllowedMethods;
            set => _AllowedMethods = value ?? new List<string>();
        }

        /// <summary>
        /// Request headers permitted in preflight responses. <c>*</c> echoes whatever the browser asks for.
        /// Default is <c>*</c>.
        /// </summary>
        public List<string> AllowedHeaders
        {
            get => _AllowedHeaders;
            set => _AllowedHeaders = value ?? new List<string>();
        }

        /// <summary>
        /// Response headers browsers may read from JavaScript, sent as <c>Access-Control-Expose-Headers</c>.
        /// Default is empty.
        /// </summary>
        public List<string> ExposedHeaders
        {
            get => _ExposedHeaders;
            set => _ExposedHeaders = value ?? new List<string>();
        }

        /// <summary>
        /// True to send <c>Access-Control-Allow-Credentials: true</c>. Cannot be combined with the <c>*</c>
        /// origin; validation rejects that combination. Default is false.
        /// </summary>
        public bool AllowCredentials { get; set; } = false;

        /// <summary>
        /// Seconds a browser may cache a preflight response, sent as <c>Access-Control-Max-Age</c>.
        /// Zero omits the header. Default is 600. Minimum is 0. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int MaxAgeSeconds
        {
            get => _MaxAgeSeconds;
            set => _MaxAgeSeconds = Math.Clamp(value, 0, 86400);
        }

        #endregion

        #region Private-Members

        private List<string> _AllowedOrigins = new List<string>();
        private List<string> _AllowedMethods = new List<string> { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" };
        private List<string> _AllowedHeaders = new List<string> { "*" };
        private List<string> _ExposedHeaders = new List<string>();
        private int _MaxAgeSeconds = 600;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CorsPolicy()
        {
        }

        #endregion
    }
}
