#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Settings;

    /// <summary>
    /// A per-name certificate as stored in the <c>tls_certificates</c> table (7.4.0), shared by every instance on the
    /// database. <see cref="Name"/> is the key: the host name (lowercase), a wildcard name, or an IP address. The
    /// certificate with its private key and intermediates is in <see cref="EncryptedPfx"/>, encrypted with
    /// <c>Management.SecretEncryptionKey</c>; it is never serialized to JSON.
    /// </summary>
    public class TlsCertificateRecord
    {
        #region Public-Members

        /// <summary>
        /// The name the certificate is stored under: a lowercase host name, a wildcard name (<c>*.example.com</c>), or an
        /// IP address. Primary key. Cannot be null or empty.
        /// </summary>
        public string Name
        {
            get => _Name;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Name));
                _Name = value.Trim();
            }
        }

        /// <summary>
        /// Every name (DNS names and IP addresses) the certificate covers. Never null.
        /// </summary>
        public List<string> HostNames
        {
            get => _HostNames;
            set => _HostNames = value ?? new List<string>();
        }

        /// <summary>
        /// Who issued it.
        /// </summary>
        public CertificateIssuerEnum Issuer { get; set; } = CertificateIssuerEnum.Acme;

        /// <summary>
        /// Why it exists: a configured name or an on-demand issuance.
        /// </summary>
        public CertificateSourceEnum Source { get; set; } = CertificateSourceEnum.Configured;

        /// <summary>
        /// SHA-1 thumbprint of the certificate (uppercase hex).
        /// </summary>
        public string Thumbprint
        {
            get => _Thumbprint;
            set => _Thumbprint = value ?? "";
        }

        /// <summary>
        /// Serial number (uppercase hex).
        /// </summary>
        public string SerialNumber
        {
            get => _SerialNumber;
            set => _SerialNumber = value ?? "";
        }

        /// <summary>
        /// Start of validity (UTC).
        /// </summary>
        public DateTime NotBeforeUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// End of validity (UTC).
        /// </summary>
        public DateTime NotAfterUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the name was first stored (UTC). Kept across renewals.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the record was last written (UTC).
        /// </summary>
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When a TLS handshake last selected it (UTC), to within about an hour; written in the background. Null when it
        /// has not been used.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// The renewal time chosen in the ACME service's renewal information window (ARI, with <c>Acme.UseRenewalInfo</c>),
        /// shared by every instance. Null when renewal follows the certificate's lifetime.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? RenewAtUtc { get; set; } = null;

        /// <summary>
        /// When this instance will renew the certificate (UTC): <see cref="RenewAtUtc"/> when it applies, else a third of
        /// the lifetime before expiry (internal CA) or <c>Acme.RenewBeforeDays</c> before expiry (ACME). Filled by the
        /// management API from <see cref="Switchboard.Core.Certificates.CertificateManager.RenewalDueFor"/>; never stored,
        /// so null when the record is read from the database directly.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? RenewalDueUtc { get; set; } = null;

        /// <summary>
        /// When to ask the ACME service for renewal information again (UTC). Null when it has not been asked.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? RenewalInfoCheckUtc { get; set; } = null;

        /// <summary>
        /// When renewal was last attempted (UTC). Null when it has not been.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? LastAttemptUtc { get; set; } = null;

        /// <summary>
        /// The error of the last failed renewal, cleared by a success. Null when the last attempt succeeded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? LastError { get; set; } = null;

        /// <summary>
        /// The PKCS#12 (leaf with its key, then the intermediates), base64, encrypted. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string EncryptedPfx
        {
            get => _EncryptedPfx;
            set => _EncryptedPfx = value ?? "";
        }

        #endregion

        #region Private-Members

        private string _Name = "unnamed";
        private List<string> _HostNames = new List<string>();
        private string _Thumbprint = "";
        private string _SerialNumber = "";
        private string _EncryptedPfx = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TlsCertificateRecord()
        {
        }

        #endregion
    }
}
