#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Cloudflare DNS for ACME DNS-01 challenges (<c>Acme.Dns.Provider</c> <see cref="AcmeDnsProviderEnum.Cloudflare"/>).
    /// </summary>
    public class AcmeCloudflareSettings
    {
        #region Public-Members

        /// <summary>
        /// Cloudflare's API base URL.
        /// </summary>
        public const string DefaultApiUrl = "https://api.cloudflare.com/client/v4";

        /// <summary>
        /// API token with the <c>Zone:DNS:Edit</c> permission for the zones of the certified names (and
        /// <c>Zone:Zone:Read</c> when <see cref="ZoneId"/> is not set). Secret: masked by the management API. Required.
        /// </summary>
        public string? ApiToken { get; set; } = null;

        /// <summary>
        /// The zone's identifier. Optional: when null, the zone is found by name (the longest zone that contains the
        /// record name), which needs <c>Zone:Zone:Read</c>. Set it when every name is in one zone.
        /// </summary>
        public string? ZoneId
        {
            get => _ZoneId;
            set => _ZoneId = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// API base URL. Default is <see cref="DefaultApiUrl"/>; change it only for a proxy or for tests.
        /// </summary>
        public string ApiUrl
        {
            get => _ApiUrl;
            set => _ApiUrl = String.IsNullOrWhiteSpace(value) ? DefaultApiUrl : value.Trim().TrimEnd('/');
        }

        #endregion

        #region Private-Members

        private string? _ZoneId = null;
        private string _ApiUrl = DefaultApiUrl;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeCloudflareSettings()
        {
        }

        #endregion
    }
}
