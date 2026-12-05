#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Phase-specific timeouts for proxied requests. A timeout in any phase fails the attempt; if no retry
    /// remains, the client receives 504 Gateway Timeout naming the phase. The endpoint's overall
    /// <c>TimeoutMs</c> continues to cap the time until response headers arrive.
    /// </summary>
    public class TimeoutPolicy
    {
        #region Public-Members

        /// <summary>
        /// Maximum milliseconds to establish the TCP (and TLS) connection to the origin. Zero (the default)
        /// leaves it bounded only by the overall timeout. Minimum is 0. Maximum is 600,000.
        /// </summary>
        public int ConnectTimeoutMs
        {
            get => _ConnectTimeoutMs;
            set => _ConnectTimeoutMs = Math.Clamp(value, 0, 600000);
        }

        /// <summary>
        /// Maximum milliseconds from sending the request until the origin's response headers arrive. Zero
        /// (the default) uses the endpoint's <c>TimeoutMs</c>. When both are set, the smaller applies.
        /// Minimum is 0. Maximum is 3,600,000.
        /// </summary>
        public int ResponseHeadersTimeoutMs
        {
            get => _ResponseHeadersTimeoutMs;
            set => _ResponseHeadersTimeoutMs = Math.Clamp(value, 0, 3600000);
        }

        /// <summary>
        /// Maximum milliseconds between consecutive reads while streaming a chunked or server-sent-events
        /// response body. Zero (the default) disables the idle timeout. Minimum is 0. Maximum is 3,600,000.
        /// </summary>
        public int IdleTimeoutMs
        {
            get => _IdleTimeoutMs;
            set => _IdleTimeoutMs = Math.Clamp(value, 0, 3600000);
        }

        #endregion

        #region Private-Members

        private int _ConnectTimeoutMs = 0;
        private int _ResponseHeadersTimeoutMs = 0;
        private int _IdleTimeoutMs = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TimeoutPolicy()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute the effective response-headers timeout given the endpoint's overall timeout.
        /// </summary>
        /// <param name="endpointTimeoutMs">The endpoint's <c>TimeoutMs</c>; zero or less means unbounded.</param>
        /// <returns>Effective timeout in milliseconds, or zero when unbounded.</returns>
        public int EffectiveResponseHeadersTimeoutMs(int endpointTimeoutMs)
        {
            int a = endpointTimeoutMs > 0 ? endpointTimeoutMs : 0;
            int b = _ResponseHeadersTimeoutMs;
            if (a == 0) return b;
            if (b == 0) return a;
            return Math.Min(a, b);
        }

        #endregion
    }
}
