#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// RFC 2136 dynamic DNS update for ACME DNS-01 challenges (<c>Acme.Dns.Provider</c>
    /// <see cref="AcmeDnsProviderEnum.Rfc2136"/>), signed with a TSIG key (RFC 8945) when one is set.
    /// </summary>
    public class AcmeRfc2136Settings
    {
        #region Public-Members

        /// <summary>
        /// The primary name server that accepts updates, as <c>host</c> or <c>host:port</c> (IPv6 in brackets:
        /// <c>[2001:db8::1]:53</c>). The port defaults to 53. Required.
        /// </summary>
        public string? Server
        {
            get => _Server;
            set => _Server = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// The zone to update (for example <c>example.com</c>). Optional: when null, it is found by asking
        /// <see cref="Server"/> for the record name's SOA.
        /// </summary>
        public string? Zone
        {
            get => _Zone;
            set => _Zone = String.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('.');
        }

        /// <summary>
        /// TSIG key name, as configured on the server (for example <c>acme-update</c>). Null sends unsigned updates,
        /// which only a server that allows updates by address accepts.
        /// </summary>
        public string? TsigKeyName
        {
            get => _TsigKeyName;
            set => _TsigKeyName = String.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('.');
        }

        /// <summary>
        /// TSIG key secret, base64 (as <c>tsig-keygen</c> prints it). Secret: masked by the management API.
        /// </summary>
        public string? TsigSecret { get; set; } = null;

        /// <summary>
        /// TSIG algorithm: <c>hmac-sha256</c> (the default) or <c>hmac-sha512</c>.
        /// </summary>
        public string TsigAlgorithm
        {
            get => _TsigAlgorithm;
            set => _TsigAlgorithm = String.IsNullOrWhiteSpace(value) ? "hmac-sha256" : value.Trim().TrimEnd('.').ToLowerInvariant();
        }

        #endregion

        #region Private-Members

        private string? _Server = null;
        private string? _Zone = null;
        private string? _TsigKeyName = null;
        private string _TsigAlgorithm = "hmac-sha256";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeRfc2136Settings()
        {
        }

        #endregion
    }
}
