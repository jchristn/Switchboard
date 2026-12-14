#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Publishes DNS-01 challenge records through an HTTP service of the operator's: POST
    /// <c>{"fqdn":"_acme-challenge.example.com.","value":"..."}</c> to <c>{Url}/present</c> and <c>{Url}/cleanup</c>
    /// (lego's <c>httpreq</c> format), with an optional bearer token. Any 2xx answer is success. Thread safe.
    /// </summary>
    internal sealed class WebhookDnsProvider : IDnsProvider, IDisposable
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "Webhook";

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeDns] ";
        private readonly AcmeWebhookSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly DnsProviderHttp _Http;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Webhook settings.</param>
        /// <param name="timeoutMs">Request timeout.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="handler">HTTP handler, for tests; null builds one.</param>
        /// <exception cref="DnsProviderException">Thrown when the URL is missing or not absolute HTTP(S).</exception>
        public WebhookDnsProvider(AcmeWebhookSettings settings, int timeoutMs, LoggingModule? logging, HttpMessageHandler? handler = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (!IsValidUrl(settings.Url)) throw new DnsProviderException("Acme.Dns.Webhook.Url must be an absolute http or https URL.");
            _Logging = logging;
            _Http = new DnsProviderHttp("webhook", timeoutMs, handler);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True for an absolute http or https URL.
        /// </summary>
        /// <param name="url">URL.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidUrl(string? url)
        {
            return !String.IsNullOrWhiteSpace(url)
                && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        /// <inheritdoc />
        public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            await PostAsync("present", recordName, value, token).ConfigureAwait(false);
            _Logging?.Debug(_Header + "webhook: presented " + recordName);
        }

        /// <inheritdoc />
        public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            await PostAsync("cleanup", recordName, value, token).ConfigureAwait(false);
            _Logging?.Debug(_Header + "webhook: cleaned up " + recordName);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Http.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task PostAsync(string action, string recordName, string value, CancellationToken token)
        {
            JsonObject body = new JsonObject
            {
                ["fqdn"] = recordName.TrimEnd('.') + ".",
                ["value"] = value
            };
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _Settings.Url + "/" + action)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            if (!String.IsNullOrEmpty(_Settings.BearerToken)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _Settings.BearerToken);
            DnsProviderHttpResponse response = await _Http.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccess)
                throw new DnsProviderException("The DNS webhook answered HTTP " + response.StatusCode + " to " + action + " for " + recordName + ": " + DnsProviderHttp.Excerpt(response.Body), response.StatusCode);
        }

        #endregion
    }
}
