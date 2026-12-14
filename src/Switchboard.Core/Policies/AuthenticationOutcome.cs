#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Collections.Generic;

    /// <summary>
    /// Result of built-in authentication.
    /// </summary>
    public class AuthenticationOutcome
    {
        #region Public-Members

        /// <summary>
        /// True when authentication succeeded.
        /// </summary>
        public bool Success { get; set; } = false;

        /// <summary>
        /// Authenticated identity. Null on failure.
        /// </summary>
        public string? Identity { get; set; } = null;

        /// <summary>
        /// Method that succeeded: <c>ApiKey</c>, <c>Credential</c>, <c>Jwt</c>, <c>Basic</c>, or <c>ForwardAuth</c>. Null on
        /// failure.
        /// </summary>
        public string? Method { get; set; } = null;

        /// <summary>
        /// Claims from a validated JWT (multi-valued claims joined with commas). Null unless JWT succeeded.
        /// </summary>
        public Dictionary<string, string>? Claims { get; set; } = null;

        /// <summary>
        /// Failure reason suitable for logs and the error body. Null on success.
        /// </summary>
        public string? FailureReason { get; set; } = null;

        /// <summary>
        /// Value for the <c>WWW-Authenticate</c> response header on failure. Null when not applicable.
        /// </summary>
        public string? Challenge { get; set; } = null;

        /// <summary>
        /// True when the failure was an expired token (reported as <c>TokenExpired</c>).
        /// </summary>
        public bool Expired { get; set; } = false;

        /// <summary>
        /// Bounded failure code for metrics (for example <c>missing</c>, <c>invalid</c>, <c>expired</c>,
        /// <c>signature</c>, <c>claim</c>, <c>endpoint_not_allowed</c>; see
        /// <see cref="Switchboard.Core.Telemetry.TelemetryLabels.AuthReason"/>). Null on success.
        /// </summary>
        public string? FailureCode { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AuthenticationOutcome()
        {
        }

        /// <summary>
        /// Create a failure.
        /// </summary>
        /// <param name="reason">Reason.</param>
        /// <param name="challenge">Optional WWW-Authenticate value.</param>
        /// <param name="code">Bounded failure code for metrics; null records <c>invalid</c>.</param>
        /// <returns>Outcome.</returns>
        public static AuthenticationOutcome Fail(string reason, string? challenge = null, string? code = null)
        {
            return new AuthenticationOutcome
            {
                Success = false,
                FailureReason = reason,
                Challenge = challenge,
                FailureCode = code ?? Switchboard.Core.Telemetry.TelemetryLabels.AuthReason.Invalid
            };
        }

        /// <summary>
        /// Create a success.
        /// </summary>
        /// <param name="identity">Identity.</param>
        /// <param name="method">Method.</param>
        /// <param name="claims">Claims; may be null.</param>
        /// <returns>Outcome.</returns>
        public static AuthenticationOutcome Succeed(string? identity, string method, Dictionary<string, string>? claims = null)
        {
            return new AuthenticationOutcome { Success = true, Identity = identity, Method = method, Claims = claims };
        }

        #endregion
    }
}
