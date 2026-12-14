#nullable enable

namespace Switchboard.Core.Acme
{
    using System;

    /// <summary>
    /// ACME Renewal Information for the served certificate, as the management API reports it (7.4.0;
    /// <see cref="AcmeStatus.RenewalInfo"/>).
    /// </summary>
    public sealed class AcmeRenewalInfoStatus
    {
        /// <summary>
        /// True when the ACME service offers renewal information (its directory has <c>renewalInfo</c>); null before the
        /// first check.
        /// </summary>
        public bool? Supported { get; set; } = null;

        /// <summary>
        /// Start of the suggested window (UTC), or null when none is known.
        /// </summary>
        public DateTime? WindowStartUtc { get; set; } = null;

        /// <summary>
        /// End of the suggested window (UTC), or null when none is known.
        /// </summary>
        public DateTime? WindowEndUtc { get; set; } = null;

        /// <summary>
        /// The renewal time chosen in the window (UTC), or null when none is known.
        /// </summary>
        public DateTime? SelectedUtc { get; set; } = null;

        /// <summary>
        /// The service's explanation URL for the window, or null.
        /// </summary>
        public string? ExplanationUrl { get; set; } = null;

        /// <summary>
        /// When the window was last fetched (UTC), or null.
        /// </summary>
        public DateTime? LastCheckUtc { get; set; } = null;

        /// <summary>
        /// When the service will be asked again (UTC), or null.
        /// </summary>
        public DateTime? NextCheckUtc { get; set; } = null;

        /// <summary>
        /// Why the last fetch failed, or null when it succeeded. A failure never affects the served certificate; renewal
        /// then falls back to <c>Acme.RenewBeforeDays</c>.
        /// </summary>
        public string? LastError { get; set; } = null;
    }
}
