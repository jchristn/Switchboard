#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The HTTP client the built-in DNS providers share the code of: no redirects, a timeout per request, and transport
    /// failures turned into <see cref="DnsProviderException"/>. Thread safe.
    /// </summary>
    internal sealed class DnsProviderHttp : IDisposable
    {
        #region Private-Members

        private readonly HttpClient _Http;
        private readonly string _Provider;
        private readonly int _TimeoutMs;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="provider">Provider name, for messages.</param>
        /// <param name="timeoutMs">Timeout of each request, in milliseconds.</param>
        /// <param name="handler">Handler, for tests; null builds one.</param>
        public DnsProviderHttp(string provider, int timeoutMs, HttpMessageHandler? handler)
        {
            _Provider = provider;
            _TimeoutMs = timeoutMs;
            _Http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, true)
            {
                Timeout = TimeSpan.FromMilliseconds(timeoutMs)
            };
            _Http.DefaultRequestHeaders.UserAgent.ParseAdd("Switchboard-ACME/" + Constants.SoftwareVersion);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send a request and read the whole answer.
        /// </summary>
        /// <param name="request">Request; disposed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status and body.</returns>
        /// <exception cref="DnsProviderException">Thrown when the API cannot be reached or does not answer in time.</exception>
        public async Task<DnsProviderHttpResponse> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            try
            {
                using HttpResponseMessage response = await _Http.SendAsync(request, token).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                return new DnsProviderHttpResponse((int)response.StatusCode, body);
            }
            catch (HttpRequestException e)
            {
                throw new DnsProviderException("Could not reach the " + _Provider + " API at " + request.RequestUri?.GetLeftPart(UriPartial.Authority) + ": " + e.Message, 0, e);
            }
            catch (TaskCanceledException e) when (!token.IsCancellationRequested)
            {
                throw new DnsProviderException("The " + _Provider + " API did not answer within " + _TimeoutMs + " ms.", 0, e);
            }
            finally
            {
                request.Dispose();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Http.Dispose();
        }

        /// <summary>
        /// The first characters of an answer body, for an error message.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <returns>At most 300 characters.</returns>
        public static string Excerpt(string? body)
        {
            string b = (body ?? "").Trim();
            return b.Length <= 300 ? b : b.Substring(0, 300) + "...";
        }

        #endregion
    }
}
