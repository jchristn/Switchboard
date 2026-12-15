#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Chooses the issuer for the names that match a pattern (7.4.0, <c>Certificates.IssuerRules</c>). Rules are tried
    /// in order and the first match wins; names no rule matches use <c>Certificates.Issuer</c>. Rules apply to the
    /// configured names (<c>Certificates.HostNames</c>) and to names obtained on demand.
    /// </summary>
    public class CertificateIssuerRule
    {
        #region Public-Members

        /// <summary>
        /// The names the rule matches, case-insensitive:
        /// an exact name (<c>localhost</c>, <c>api.example.com</c>);
        /// <c>*.suffix</c> for every name under the suffix at any depth (<c>*.internal</c> matches <c>a.internal</c> and
        /// <c>a.b.internal</c>, not <c>internal</c>);
        /// <c>IP</c> for every IP address literal;
        /// or a CIDR block (<c>10.0.0.0/8</c>, <c>fd00::/8</c>) for the IP addresses in it.
        /// Default is empty, which matches nothing. Trimmed.
        /// </summary>
        public string Pattern
        {
            get => _Pattern;
            set => _Pattern = (value ?? "").Trim();
        }

        /// <summary>
        /// The issuer for matching names. Default is <see cref="CertificateIssuerEnum.Internal"/>.
        /// </summary>
        public CertificateIssuerEnum Issuer { get; set; } = CertificateIssuerEnum.Internal;

        #endregion

        #region Private-Members

        private string _Pattern = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CertificateIssuerRule()
        {
        }

        /// <summary>
        /// Instantiate with a pattern and an issuer.
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <param name="issuer">Issuer.</param>
        public CertificateIssuerRule(string pattern, CertificateIssuerEnum issuer)
        {
            Pattern = pattern;
            Issuer = issuer;
        }

        #endregion
    }
}
