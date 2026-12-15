#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Switchboard's internal certificate authority (7.4.0, <c>Certificates.InternalCa</c>). When enabled, Switchboard
    /// creates a root CA (long-lived) and an intermediate CA (shorter-lived, rotated before it expires) with ECDSA keys,
    /// stores both encrypted in the database (shared by every instance), and issues server certificates for
    /// <c>localhost</c>, IP addresses, and internal names from the intermediate. The root's key signs only
    /// intermediates. Clients trust the certificates once the root is installed in their trust store
    /// (<c>GET /tls/root-ca</c>); Switchboard never installs it anywhere. Changes require a restart.
    /// </summary>
    public class InternalCaSettings
    {
        #region Public-Members

        /// <summary>
        /// Enable the internal CA. Default is false. With it on, TLS listeners that have no certificate of their own
        /// (no <c>Ssl.PfxCertificateFile</c>) and are not served by ACME get a default certificate from it for
        /// <c>localhost</c>, the loopback addresses, and the listener's host name.
        /// </summary>
        public bool Enable { get; set; } = false;

        /// <summary>
        /// Common name of the root CA; the intermediate is named after it with " Intermediate". Default is
        /// <c>Switchboard Internal CA</c>. At most 60 characters. Used only when the root is created; changing it later
        /// does not replace an existing root.
        /// </summary>
        public string Name
        {
            get => _Name;
            set => _Name = String.IsNullOrWhiteSpace(value) ? "Switchboard Internal CA" : value.Trim();
        }

        /// <summary>
        /// Validity of the root CA, in days. Default is 3,650 (ten years). Minimum is 365. Maximum is 36,500. Values are
        /// clamped. Used when the root is created.
        /// </summary>
        public int RootValidityDays
        {
            get => _RootValidityDays;
            set => _RootValidityDays = Math.Clamp(value, 365, 36500);
        }

        /// <summary>
        /// Validity of each intermediate CA, in days. A new intermediate is created when a third of this is left. Default
        /// is 365. Minimum is 7. Maximum is 3,650. Values are clamped. Never longer than what is left of the root.
        /// </summary>
        public int IntermediateValidityDays
        {
            get => _IntermediateValidityDays;
            set => _IntermediateValidityDays = Math.Clamp(value, 7, 3650);
        }

        /// <summary>
        /// Validity of the server certificates it issues, in days. They are renewed when a third of this is left.
        /// Default is 30. Minimum is 1. Maximum is 397 (the most browsers accept). Values are clamped. Never longer
        /// than what is left of the intermediate.
        /// </summary>
        public int LeafValidityDays
        {
            get => _LeafValidityDays;
            set => _LeafValidityDays = Math.Clamp(value, 1, 397);
        }

        /// <summary>
        /// Optional name constraints (RFC 5280 section 4.2.1.10) placed on each new intermediate, so it can sign only
        /// certificates for these names even if its key leaks: DNS suffixes (<c>internal</c>, <c>local</c>,
        /// <c>localhost</c>, <c>example.corp</c>; each permits the name itself and every name under it) and CIDR blocks
        /// (<c>127.0.0.0/8</c>, <c>10.0.0.0/8</c>, <c>::1/128</c>). Empty (the default) adds no constraint. Names outside
        /// the constraints are refused before they are issued. Applies to intermediates created after a change.
        /// Never null.
        /// </summary>
        public List<string> PermittedNames
        {
            get => _PermittedNames;
            set => _PermittedNames = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private string _Name = "Switchboard Internal CA";
        private int _RootValidityDays = 3650;
        private int _IntermediateValidityDays = 365;
        private int _LeafValidityDays = 30;
        private List<string> _PermittedNames = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public InternalCaSettings()
        {
        }

        #endregion
    }
}
