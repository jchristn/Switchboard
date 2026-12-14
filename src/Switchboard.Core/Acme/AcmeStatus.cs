#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Automatic TLS status, as the management API reports it.
    /// </summary>
    public sealed class AcmeStatus
    {
        /// <summary>
        /// True when ACME is enabled.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// ACME directory URL.
        /// </summary>
        public string? DirectoryUrl { get; set; } = null;

        /// <summary>
        /// Host names being certified, sorted, capped at <see cref="MaxListedNames"/> (100); <see cref="HostNameCount"/>
        /// is the full count. An order takes at most <c>AcmeSettings.MaxHostNames</c> (100) names, so the list is never
        /// cut; names past that are in <see cref="ExcludedHostNames"/>. Never null.
        /// </summary>
        public List<string> HostNames { get; set; } = new List<string>();

        /// <summary>
        /// Number of host names being certified, including any left out of <see cref="HostNames"/>.
        /// </summary>
        public int HostNameCount { get; set; } = 0;

        /// <summary>
        /// Configured names that cannot be certified (with HTTP-01: wildcards; always: IP addresses, single labels, malformed
        /// names), sorted,
        /// capped at <see cref="MaxListedNames"/> (100); <see cref="SkippedHostNameCount"/> is the full count. Never null.
        /// </summary>
        public List<string> SkippedHostNames { get; set; } = new List<string>();

        /// <summary>
        /// Number of configured names that cannot be certified, including any left out of <see cref="SkippedHostNames"/>.
        /// </summary>
        public int SkippedHostNameCount { get; set; } = 0;

        /// <summary>
        /// Certifiable names left out of the certificate because the order already holds <c>AcmeSettings.MaxHostNames</c>
        /// (100) names (<c>Acme.HostNames</c> first, then endpoint host names, each in name order). Sorted, capped at
        /// <see cref="MaxListedNames"/> (100); <see cref="ExcludedHostNameCount"/> is the full count. Never null.
        /// </summary>
        public List<string> ExcludedHostNames { get; set; } = new List<string>();

        /// <summary>
        /// Number of certifiable names left out of the certificate, including any left out of <see cref="ExcludedHostNames"/>.
        /// </summary>
        public int ExcludedHostNameCount { get; set; } = 0;

        /// <summary>
        /// Days before expiry that renewal starts.
        /// </summary>
        public int RenewBeforeDays { get; set; } = 30;

        /// <summary>
        /// The certificate being served, or null.
        /// </summary>
        public AcmeCertificateInfo? Certificate { get; set; } = null;

        /// <summary>
        /// When the served certificate is due for renewal (UTC), or null for a placeholder: the time chosen in the ARI window
        /// when renewal information is in use and known, else <see cref="RenewBeforeDays"/> before expiry.
        /// </summary>
        public DateTime? RenewalDueUtc { get; set; } = null;

        /// <summary>
        /// Last attempt to obtain a certificate (UTC).
        /// </summary>
        public DateTime? LastAttemptUtc { get; set; } = null;

        /// <summary>
        /// Last successful attempt (UTC).
        /// </summary>
        public DateTime? LastSuccessUtc { get; set; } = null;

        /// <summary>
        /// Last check of the stored certificate (UTC).
        /// </summary>
        public DateTime? LastCheckUtc { get; set; } = null;

        /// <summary>
        /// Next scheduled check (UTC).
        /// </summary>
        public DateTime? NextCheckUtc { get; set; } = null;

        /// <summary>
        /// Why the last check or attempt failed, or null when it succeeded.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// True while a certificate is being obtained.
        /// </summary>
        public bool Renewing { get; set; } = false;

        /// <summary>
        /// Certificates obtained by this instance since startup.
        /// </summary>
        public long Renewals { get; set; } = 0;

        /// <summary>
        /// Failed attempts by this instance since startup.
        /// </summary>
        public long Failures { get; set; } = 0;

        /// <summary>
        /// How control of the names is proven (7.4.0): <c>Acme.ChallengeType</c>.
        /// </summary>
        public AcmeChallengeTypeEnum ChallengeType { get; set; } = AcmeChallengeTypeEnum.Http01;

        /// <summary>
        /// The DNS provider for DNS-01 (7.4.0): <c>Cloudflare</c>, <c>Route53</c>, <c>Rfc2136</c>, <c>Webhook</c>, or
        /// <c>host:{Name}</c> for one supplied in code; null with HTTP-01 or when none is configured.
        /// </summary>
        public string? DnsProvider { get; set; } = null;

        /// <summary>
        /// True when <c>Acme.UseRenewalInfo</c> is set (7.4.0).
        /// </summary>
        public bool UseRenewalInfo { get; set; } = false;

        /// <summary>
        /// ACME Renewal Information for the served certificate (7.4.0), or null when <see cref="UseRenewalInfo"/> is off
        /// or no certificate has been issued.
        /// </summary>
        public AcmeRenewalInfoStatus? RenewalInfo { get; set; } = null;

        /// <summary>
        /// Why the certificate will next be obtained (7.4.0); <see cref="RenewalDueUtc"/> says when.
        /// </summary>
        public AcmeRenewalReasonEnum? NextRenewalReason { get; set; } = null;

        /// <summary>
        /// The most names listed in <see cref="HostNames"/>, <see cref="SkippedHostNames"/>, <see cref="ExcludedHostNames"/>,
        /// and <see cref="AcmeCertificateInfo.DnsNames"/>.
        /// </summary>
        public const int MaxListedNames = 100;
    }

    /// <summary>
    /// The certificate being served.
    /// </summary>
    public sealed class AcmeCertificateInfo
    {
        /// <summary>
        /// Subject distinguished name.
        /// </summary>
        public string Subject { get; set; } = "";

        /// <summary>
        /// Issuer distinguished name.
        /// </summary>
        public string Issuer { get; set; } = "";

        /// <summary>
        /// DNS names (subject alternative names), capped at <see cref="AcmeStatus.MaxListedNames"/> (100);
        /// <see cref="DnsNameCount"/> is the full count. Never null.
        /// </summary>
        public List<string> DnsNames { get; set; } = new List<string>();

        /// <summary>
        /// Number of DNS names on the certificate, including any left out of <see cref="DnsNames"/>.
        /// </summary>
        public int DnsNameCount { get; set; } = 0;

        /// <summary>
        /// Start of validity (UTC).
        /// </summary>
        public DateTime NotBeforeUtc { get; set; }

        /// <summary>
        /// End of validity (UTC).
        /// </summary>
        public DateTime NotAfterUtc { get; set; }

        /// <summary>
        /// SHA-1 thumbprint (hex).
        /// </summary>
        public string Thumbprint { get; set; } = "";

        /// <summary>
        /// Serial number (hex).
        /// </summary>
        public string SerialNumber { get; set; } = "";

        /// <summary>
        /// True for the temporary self-signed certificate served until one is issued.
        /// </summary>
        public bool Placeholder { get; set; } = false;
    }
}
