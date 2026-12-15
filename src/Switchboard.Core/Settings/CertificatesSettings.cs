#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Certificates per host name (7.4.0, <c>Certificates</c>): certificates kept for each name (encrypted in the
    /// database, shared by every instance) and chosen during the TLS handshake by the name the client sends (SNI), in
    /// this order: an exact name, a wildcard, a certificate obtained on demand (<see cref="OnDemand"/>), and finally the
    /// listener's own certificate (the ACME certificate, its <c>PfxCertificateFile</c>, or a default certificate).
    /// Certificates come from ACME (<c>Acme</c>) or the internal CA (<see cref="InternalCa"/>), chosen per name by
    /// <see cref="Issuer"/> and <see cref="IssuerRules"/>. Everything here is off by default: with no host names, no
    /// on-demand issuance, and no internal CA, TLS listeners work exactly as before. Changes require a restart.
    /// </summary>
    public class CertificatesSettings
    {
        #region Public-Members

        /// <summary>
        /// The most entries <see cref="HostNames"/> takes.
        /// </summary>
        public const int MaxConfiguredHostNames = 1000;

        /// <summary>
        /// Names to keep a certificate of their own for, one certificate per name: exact names, wildcard names
        /// (<c>*.example.com</c>: ACME with DNS-01, or the internal CA), and with the internal CA, IP addresses and single
        /// labels such as <c>localhost</c>. Each is issued at startup if missing and renewed on its own schedule. At most
        /// <see cref="MaxConfiguredHostNames"/> (1,000). Default is empty. Never null.
        /// </summary>
        public List<string> HostNames
        {
            get => _HostNames;
            set => _HostNames = value ?? new List<string>();
        }

        /// <summary>
        /// The issuer for names no rule in <see cref="IssuerRules"/> matches. Default is
        /// <see cref="CertificateIssuerEnum.Acme"/>.
        /// </summary>
        public CertificateIssuerEnum Issuer { get; set; } = CertificateIssuerEnum.Acme;

        /// <summary>
        /// Per-name issuer rules, tried in order (for example <c>*.internal</c>, <c>*.local</c>, <c>localhost</c>, and
        /// <c>IP</c> to the internal CA). Default is empty. Never null.
        /// </summary>
        public List<CertificateIssuerRule> IssuerRules
        {
            get => _IssuerRules;
            set => _IssuerRules = value ?? new List<CertificateIssuerRule>();
        }

        /// <summary>
        /// The most certificates kept in the database. When a new on-demand certificate would exceed it, the on-demand
        /// certificate used least recently is deleted first; configured names are never deleted, and when only they are
        /// left, on-demand issuance is refused. Default is 0 (no limit). Minimum is 0. Maximum is 1,000,000. Values are
        /// clamped.
        /// </summary>
        public int MaxCertificates
        {
            get => _MaxCertificates;
            set => _MaxCertificates = Math.Clamp(value, 0, 1000000);
        }

        /// <summary>
        /// How often stored certificates are checked for renewal and the list of stored certificates is reloaded from
        /// the database (to pick up certificates other instances issued or renewed), in seconds. Default is 300.
        /// Minimum is 10. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int CheckIntervalSeconds
        {
            get => _CheckIntervalSeconds;
            set => _CheckIntervalSeconds = Math.Clamp(value, 10, 86400);
        }

        /// <summary>
        /// On-demand TLS. Never null.
        /// </summary>
        public OnDemandTlsSettings OnDemand
        {
            get => _OnDemand;
            set => _OnDemand = value ?? new OnDemandTlsSettings();
        }

        /// <summary>
        /// The internal certificate authority. Never null.
        /// </summary>
        public InternalCaSettings InternalCa
        {
            get => _InternalCa;
            set => _InternalCa = value ?? new InternalCaSettings();
        }

        /// <summary>
        /// True when any feature here is on (configured host names, on-demand issuance, or the internal CA), so
        /// Switchboard chooses certificates per handshake. Not serialized.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsActive
        {
            get => _HostNames.Any(h => !String.IsNullOrWhiteSpace(h)) || _OnDemand.Enable || _InternalCa.Enable;
        }

        #endregion

        #region Private-Members

        private List<string> _HostNames = new List<string>();
        private List<CertificateIssuerRule> _IssuerRules = new List<CertificateIssuerRule>();
        private int _MaxCertificates = 0;
        private int _CheckIntervalSeconds = 300;
        private OnDemandTlsSettings _OnDemand = new OnDemandTlsSettings();
        private InternalCaSettings _InternalCa = new InternalCaSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CertificatesSettings()
        {
        }

        #endregion
    }
}
