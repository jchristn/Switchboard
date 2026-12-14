#nullable enable

namespace Switchboard.Core.Acme
{
    using System;

    /// <summary>
    /// Renewal information as stored in the database (7.4.0): the ARI window of one certificate and the renewal time
    /// chosen in it, so every instance sharing the database renews at the same time and asks the ACME service no more
    /// often than it allows.
    /// </summary>
    public sealed class AcmeStoredRenewalInfo
    {
        /// <summary>
        /// ARI identifier of the certificate (<see cref="AcmeRenewalInfo.CertificateIdentifier"/>).
        /// </summary>
        public string CertificateId { get; set; } = "";

        /// <summary>
        /// Start of the suggested window (UTC).
        /// </summary>
        public DateTime WindowStartUtc { get; set; }

        /// <summary>
        /// End of the suggested window (UTC).
        /// </summary>
        public DateTime WindowEndUtc { get; set; }

        /// <summary>
        /// The renewal time chosen in the window (UTC).
        /// </summary>
        public DateTime RenewAtUtc { get; set; }

        /// <summary>
        /// The service's explanation URL, or null.
        /// </summary>
        public string? ExplanationUrl { get; set; } = null;

        /// <summary>
        /// When the window was last fetched (UTC).
        /// </summary>
        public DateTime CheckedUtc { get; set; }

        /// <summary>
        /// When to ask the service again (UTC), from its <c>Retry-After</c>.
        /// </summary>
        public DateTime NextCheckUtc { get; set; }
    }
}
