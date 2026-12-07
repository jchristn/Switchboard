#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Globalization;

    /// <summary>
    /// Decides whether a health probe response is healthy under an origin's <see cref="HealthCheckRules"/>,
    /// and builds the probe target. Stateless and thread-safe.
    /// </summary>
    public static class HealthProbeEvaluator
    {
        #region Public-Members

        /// <summary>
        /// Maximum number of response body bytes inspected by <see cref="HealthCheckRules.BodyContains"/>.
        /// </summary>
        public const int MaxBodyBytes = 1048576;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine whether a body read is needed to evaluate the rules.
        /// </summary>
        /// <param name="rules">Rules; may be null.</param>
        /// <returns>True when a body check is configured.</returns>
        public static bool NeedsBody(HealthCheckRules? rules)
        {
            return rules != null && !String.IsNullOrEmpty(rules.BodyContains);
        }

        /// <summary>
        /// Determine whether redirects should be followed: only when no explicit status set is configured,
        /// so that a configured set can match a 3xx response.
        /// </summary>
        /// <param name="rules">Rules; may be null.</param>
        /// <returns>True to follow redirects.</returns>
        public static bool FollowRedirects(HealthCheckRules? rules)
        {
            return rules == null || String.IsNullOrWhiteSpace(rules.ExpectedStatusCodes);
        }

        /// <summary>
        /// Evaluate a probe response.
        /// Without rules (or with an empty or invalid status set) any 2xx status is healthy.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="body">Response body text; may be null.</param>
        /// <param name="rules">Rules; may be null.</param>
        /// <param name="failureReason">Why the probe failed; null on success.</param>
        /// <returns>True when healthy.</returns>
        public static bool Evaluate(int statusCode, string? body, HealthCheckRules? rules, out string? failureReason)
        {
            return Evaluate(statusCode, body, rules, out failureReason, out _);
        }

        /// <summary>
        /// Evaluate a probe response, also returning a bounded failure code for metrics.
        /// Without rules (or with an empty or invalid status set) any 2xx status is healthy.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="body">Response body text; may be null.</param>
        /// <param name="rules">Rules; may be null.</param>
        /// <param name="failureReason">Why the probe failed; null on success.</param>
        /// <param name="failureCode">Bounded failure code (<c>status_mismatch</c>, <c>redirect</c>, or <c>body_mismatch</c>); null on success.</param>
        /// <returns>True when healthy.</returns>
        public static bool Evaluate(int statusCode, string? body, HealthCheckRules? rules, out string? failureReason, out string? failureCode)
        {
            failureReason = null;
            failureCode = null;

            StatusCodeSet? expected = null;
            if (rules != null && !String.IsNullOrWhiteSpace(rules.ExpectedStatusCodes))
                StatusCodeSet.TryParse(rules.ExpectedStatusCodes, out expected, out _);

            bool statusOk = expected != null ? expected.Contains(statusCode) : (statusCode >= 200 && statusCode <= 299);
            if (!statusOk)
            {
                failureReason = "HTTP " + statusCode.ToString(CultureInfo.InvariantCulture)
                    + (expected != null ? " not in expected status codes " + rules!.ExpectedStatusCodes : "");
                failureCode = statusCode >= 300 && statusCode <= 399
                    ? Switchboard.Core.Telemetry.TelemetryLabels.HealthReason.Redirect
                    : Switchboard.Core.Telemetry.TelemetryLabels.HealthReason.StatusMismatch;
                return false;
            }

            if (NeedsBody(rules))
            {
                if (body == null || body.IndexOf(rules!.BodyContains!, StringComparison.Ordinal) < 0)
                {
                    failureReason = "Response body does not contain expected text";
                    failureCode = Switchboard.Core.Telemetry.TelemetryLabels.HealthReason.BodyMismatch;
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Build the probe URL for an origin.
        /// </summary>
        /// <param name="ssl">True for HTTPS.</param>
        /// <param name="hostname">Origin hostname.</param>
        /// <param name="originPort">Origin port.</param>
        /// <param name="path">Health check path; null means "/".</param>
        /// <param name="rules">Rules; may be null. A non-zero <see cref="HealthCheckRules.Port"/> overrides the origin port.</param>
        /// <returns>URL.</returns>
        /// <exception cref="ArgumentNullException">Thrown when hostname is null.</exception>
        public static string BuildUrl(bool ssl, string hostname, int originPort, string? path, HealthCheckRules? rules)
        {
            ArgumentNullException.ThrowIfNull(hostname);
            int port = rules != null && rules.Port > 0 ? rules.Port : originPort;
            string host = hostname.Contains(':') && !hostname.StartsWith("[", StringComparison.Ordinal) ? "[" + hostname + "]" : hostname;
            string p = String.IsNullOrEmpty(path) ? "/" : (path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path);
            return (ssl ? "https://" : "http://") + host + ":" + port.ToString(CultureInfo.InvariantCulture) + p;
        }

        #endregion
    }
}
