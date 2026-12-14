#nullable enable

namespace SampleGateway
{
    using System;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Acme;

    /// <summary>
    /// A sample DNS provider for ACME DNS-01 (7.4.0): it adds and removes TXT values through a company's own DNS API
    /// (<c>POST {api}/txt</c> and <c>DELETE {api}/txt</c> with a JSON body of <c>name</c> and <c>value</c>). The sample
    /// gateway does not use ACME, so nothing here runs when it starts; <c>docs/EMBEDDING.md</c> quotes this class.
    /// Thread safe: the only state is a thread-safe <see cref="HttpClient"/>.
    /// </summary>
    public sealed class CorpDnsProvider : IDnsProvider, IDisposable
    {
        // guide:begin dns-provider
        private readonly HttpClient _Http;

        /// <summary>
        /// Create the provider.
        /// </summary>
        /// <param name="api">Base URL of the DNS API, for example <c>https://dns.corp.example/v1/</c>.</param>
        /// <param name="apiToken">Bearer token for the DNS API, from the host's own secret store.</param>
        public CorpDnsProvider(Uri api, string apiToken)
        {
            ArgumentNullException.ThrowIfNull(api);
            ArgumentException.ThrowIfNullOrEmpty(apiToken);
            _Http = new HttpClient { BaseAddress = api, Timeout = TimeSpan.FromSeconds(30) };
            _Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
        }

        /// <summary>
        /// Name shown in logs and in <c>GET /acme</c> (as <c>host:corp-dns</c>).
        /// </summary>
        public string Name => "corp-dns";

        /// <summary>
        /// Add the value beside any others already at the name (a wildcard and its base name share one name).
        /// </summary>
        /// <param name="recordName">Full name without the trailing dot, for example <c>_acme-challenge.example.com</c>.</param>
        /// <param name="value">TXT value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            using HttpResponseMessage response = await _Http.PostAsJsonAsync("txt", new { name = recordName, value }, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new DnsProviderException("corp-dns refused the TXT record for " + recordName, (int)response.StatusCode);
        }

        /// <summary>
        /// Remove only this value; a value that is already gone is not an error.
        /// </summary>
        /// <param name="recordName">Record name, as given to <see cref="CreateTxtRecordAsync"/>.</param>
        /// <param name="value">TXT value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, "txt")
            {
                Content = JsonContent.Create(new { name = recordName, value })
            };
            using HttpResponseMessage response = await _Http.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && (int)response.StatusCode != 404)
                throw new DnsProviderException("corp-dns did not remove the TXT record for " + recordName, (int)response.StatusCode);
        }
        // guide:end dns-provider

        // guide:begin dns-provider-host
        /// <summary>
        /// Host options that use this provider for every DNS-01 challenge, in place of <c>Acme.Dns.Provider</c>.
        /// </summary>
        /// <param name="api">Base URL of the DNS API.</param>
        /// <param name="apiToken">Bearer token for the DNS API.</param>
        /// <returns>Host options for <see cref="SwitchboardDaemon"/>.</returns>
        public static SwitchboardHostOptions HostOptions(Uri api, string apiToken)
        {
            return new SwitchboardHostOptions { DnsProvider = new CorpDnsProvider(api, apiToken) };
        }
        // guide:end dns-provider-host

        /// <summary>
        /// Dispose the HTTP client. The daemon never disposes a provider; the host does, after the daemon stops.
        /// </summary>
        public void Dispose()
        {
            _Http.Dispose();
        }
    }
}
