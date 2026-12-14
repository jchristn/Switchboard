#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// An HTTP service of your own that publishes ACME DNS-01 challenge records (<c>Acme.Dns.Provider</c>
    /// <see cref="AcmeDnsProviderEnum.Webhook"/>). Switchboard POSTs <c>{"fqdn":"_acme-challenge.example.com.","value":"..."}</c>
    /// to <c>{Url}/present</c> before validation and to <c>{Url}/cleanup</c> afterwards (the format of lego's
    /// <c>httpreq</c> provider); any 2xx answer is success.
    /// </summary>
    public class AcmeWebhookSettings
    {
        #region Public-Members

        /// <summary>
        /// Base URL (absolute <c>http</c> or <c>https</c>); <c>/present</c> and <c>/cleanup</c> are appended. Required.
        /// </summary>
        public string? Url
        {
            get => _Url;
            set => _Url = String.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('/');
        }

        /// <summary>
        /// Bearer token sent as <c>Authorization: Bearer {token}</c>, or null to send none. Secret: masked by the
        /// management API.
        /// </summary>
        public string? BearerToken { get; set; } = null;

        #endregion

        #region Private-Members

        private string? _Url = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeWebhookSettings()
        {
        }

        #endregion
    }
}
