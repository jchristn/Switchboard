#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Additional criteria for an origin's active health check. With the defaults, a check succeeds on any
    /// 2xx response (redirects are followed), as in earlier releases.
    /// </summary>
    public class HealthCheckRules
    {
        #region Public-Members

        /// <summary>
        /// Status codes that count as healthy, as a comma-separated list of codes and inclusive ranges, for
        /// example <c>200-299,301</c>. When set, redirects are not followed so 3xx codes can be matched.
        /// Null or empty (the default) means any 2xx after following redirects.
        /// </summary>
        public string? ExpectedStatusCodes { get; set; } = null;

        /// <summary>
        /// Text the response body must contain (ordinal comparison). Null (the default) skips the body check.
        /// The body is read up to 64 KiB.
        /// </summary>
        public string? BodyContains { get; set; } = null;

        /// <summary>
        /// Extra request headers sent with each probe. Default is empty.
        /// </summary>
        public Dictionary<string, string> Headers
        {
            get => _Headers;
            set => _Headers = value ?? new Dictionary<string, string>();
        }

        /// <summary>
        /// <c>Host</c> header sent with each probe, for origins that route by virtual host. Null (the default)
        /// uses the origin's hostname and port.
        /// </summary>
        public string? HostHeader { get; set; } = null;

        /// <summary>
        /// Port probed instead of the origin's traffic port, for origins that expose health on a separate
        /// port. Zero (the default) uses the origin's port. Minimum is 0. Maximum is 65,535.
        /// </summary>
        public int Port
        {
            get => _Port;
            set => _Port = Math.Clamp(value, 0, 65535);
        }

        /// <summary>
        /// Probe timeout in milliseconds. Default is 1,000. Minimum is 100. Maximum is 60,000.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 100, 60000);
        }

        #endregion

        #region Private-Members

        private Dictionary<string, string> _Headers = new Dictionary<string, string>();
        private int _Port = 0;
        private int _TimeoutMs = 1000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public HealthCheckRules()
        {
        }

        #endregion
    }
}
