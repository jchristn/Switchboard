namespace Test.Benchmark.Load
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// Sends one load request and checks it: status 200, the expected group answered, and the full body arrived. A
    /// misrouted or short response is a failure, never a success. Stateless; thread safe.
    /// </summary>
    public static class LoadRequest
    {
        #region Public-Methods

        /// <summary>
        /// Send a request: a GET, or a POST when the target has a body.
        /// </summary>
        /// <param name="client">Pooled HTTP client.</param>
        /// <param name="target">Target.</param>
        /// <param name="token">Cancellation token (Ctrl+C only; in-flight requests are allowed to finish at a deadline).</param>
        /// <returns>Outcome. Never null.</returns>
        public static async Task<LoadResponse> ExecuteAsync(HttpClient client, LoadTarget target, CancellationToken token)
        {
            LoadResponse result = new LoadResponse();
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(target.Body == null ? HttpMethod.Get : HttpMethod.Post, target.Url))
                {
                    if (target.Body != null) request.Content = new ByteArrayContent(target.Body);
                    using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        long bytes = 0;
                        using (Stream body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[16384];
                            int read;
                            while ((read = await body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0) bytes += read;
                        }

                        result.StubId = response.Headers.TryGetValues(StubProtocol.StubIdHeader, out IEnumerable<string>? ids) ? ids.FirstOrDefault() : null;
                        string? group = response.Headers.TryGetValues(StubProtocol.StubGroupHeader, out IEnumerable<string>? groups) ? groups.FirstOrDefault() : null;

                        int status = (int)response.StatusCode;
                        if (status != 200) result.Error = "status-" + status;
                        else if (!String.Equals(group, target.ExpectedGroup, StringComparison.Ordinal)) result.Error = "misroute";
                        else if (bytes != target.ExpectedBytes) result.Error = "short-body";
                    }
                }
            }
            catch (HttpRequestException e)
            {
                result.Error = "transport";
                result.Detail = e.Message + (e.InnerException != null ? " (" + e.InnerException.Message + ")" : "");
            }
            catch (IOException e)
            {
                result.Error = "io";
                result.Detail = e.Message;
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                result.Error = "timeout";
            }
            return result;
        }

        #endregion
    }
}
