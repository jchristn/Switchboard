#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// On-demand TLS (7.4.0, <c>Certificates.OnDemand</c>): when a TLS handshake names a host that has no certificate,
    /// decide whether the name is allowed, obtain a certificate for it during the handshake, store it, and serve it.
    /// A name is issued only when it passes every configured gate: <see cref="AllowedNames"/> (when not empty),
    /// <see cref="AskUrl"/> (when set), and the host's <c>SwitchboardHostOptions.OnDemandTlsAllowed</c> hook (when set).
    /// With no gate configured, only names an issuer rule explicitly sends to the internal CA are issued; nothing is ever
    /// issued from ACME without a gate. Changes require a restart.
    /// </summary>
    public class OnDemandTlsSettings
    {
        #region Public-Members

        /// <summary>
        /// Obtain certificates on demand. Default is false.
        /// </summary>
        public bool Enable { get; set; } = false;

        /// <summary>
        /// Ask this URL before issuing: Switchboard sends <c>GET {AskUrl}?domain={name}</c> (appended with <c>&amp;</c>
        /// when the URL already has a query) and issues only when the answer is <c>200</c>. Any other status, a timeout,
        /// or an error refuses the name. Absolute <c>http</c> or <c>https</c> URL. Default is null (no ask check).
        /// </summary>
        public string? AskUrl
        {
            get => _AskUrl;
            set => _AskUrl = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Timeout for the ask request, in milliseconds. Default is 5,000. Minimum is 100. Maximum is 60,000. Values are
        /// clamped.
        /// </summary>
        public int AskTimeoutMs
        {
            get => _AskTimeoutMs;
            set => _AskTimeoutMs = Math.Clamp(value, 100, 60000);
        }

        /// <summary>
        /// Names that may be issued on demand, in the pattern syntax of <see cref="CertificateIssuerRule.Pattern"/>
        /// (exact names, <c>*.suffix</c>, <c>IP</c>, CIDR blocks). When not empty, a name must match one of them. Default
        /// is empty (no allow-list). Never null.
        /// </summary>
        public List<string> AllowedNames
        {
            get => _AllowedNames;
            set => _AllowedNames = value ?? new List<string>();
        }

        /// <summary>
        /// Longest a TLS handshake waits for an on-demand certificate, in milliseconds. When issuance takes longer, or
        /// fails, the handshake gets the listener's default certificate; issuance that is still running finishes in
        /// the background, so a later handshake gets the new certificate. Default is 10,000. Minimum is 500. Maximum is
        /// 25,000 (below the web server's own 30-second limit). Values are clamped.
        /// </summary>
        public int HandshakeTimeoutMs
        {
            get => _HandshakeTimeoutMs;
            set => _HandshakeTimeoutMs = Math.Clamp(value, 500, 25000);
        }

        /// <summary>
        /// Most certificates issued on demand per minute, per instance. A name over the limit gets the default
        /// certificate without being remembered as refused, so a later handshake can try again. Default is 10. Minimum
        /// is 1. Maximum is 1,000. Values are clamped.
        /// </summary>
        public int MaxIssuancesPerMinute
        {
            get => _MaxIssuancesPerMinute;
            set => _MaxIssuancesPerMinute = Math.Clamp(value, 1, 1000);
        }

        /// <summary>
        /// Most on-demand issuances running at once, per instance. Further names wait for a slot within the handshake
        /// timeout. Default is 2. Minimum is 1. Maximum is 64. Values are clamped.
        /// </summary>
        public int MaxConcurrentIssuances
        {
            get => _MaxConcurrentIssuances;
            set => _MaxConcurrentIssuances = Math.Clamp(value, 1, 64);
        }

        /// <summary>
        /// How long a refused name (by the allow-list, the ask URL, or the hook) is remembered, in seconds; handshakes
        /// for it get the default certificate without asking again. Default is 300. Minimum is 0 (not remembered).
        /// Maximum is 86,400. Values are clamped.
        /// </summary>
        public int RefusedCacheSeconds
        {
            get => _RefusedCacheSeconds;
            set => _RefusedCacheSeconds = Math.Clamp(value, 0, 86400);
        }

        /// <summary>
        /// How long a name whose issuance failed is remembered, in seconds, before it is tried again. Default is 600.
        /// Minimum is 0 (not remembered). Maximum is 86,400. Values are clamped.
        /// </summary>
        public int FailureCacheSeconds
        {
            get => _FailureCacheSeconds;
            set => _FailureCacheSeconds = Math.Clamp(value, 0, 86400);
        }

        #endregion

        #region Private-Members

        private string? _AskUrl = null;
        private int _AskTimeoutMs = 5000;
        private List<string> _AllowedNames = new List<string>();
        private int _HandshakeTimeoutMs = 10000;
        private int _MaxIssuancesPerMinute = 10;
        private int _MaxConcurrentIssuances = 2;
        private int _RefusedCacheSeconds = 300;
        private int _FailureCacheSeconds = 600;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OnDemandTlsSettings()
        {
        }

        #endregion
    }
}
