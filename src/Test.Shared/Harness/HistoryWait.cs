#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Diagnostics;
    using System.Threading.Tasks;
    using Switchboard.Core.Services;

    /// <summary>
    /// Waits for history records of requests a test has sent. Both history services are handed a request after its response
    /// was sent, so a client can read the response, ask the service to flush, and find the queue still empty. These methods
    /// wait until the service has decided about the expected number of requests, then flush.
    /// </summary>
    public static class HistoryWait
    {
        #region Private-Members

        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(30);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Wait until request history has written, sampled out, skipped (disabled), or dropped a number of requests.
        /// </summary>
        /// <param name="service">Request history service.</param>
        /// <param name="requests">Requests sent since the service started.</param>
        /// <returns>Task.</returns>
        /// <exception cref="TimeoutException">Thrown when the requests do not arrive within 30 seconds.</exception>
        public static async Task RequestsAsync(RequestHistoryCaptureService service, long requests)
        {
            ArgumentNullException.ThrowIfNull(service);
            await UntilAsync(
                () => service.Written + service.SampledOut + service.Disabled + service.Dropped >= requests,
                () => "request history: expected " + requests + " request(s), written " + service.Written + ", sampled out " + service.SampledOut
                    + ", disabled " + service.Disabled + ", dropped " + service.Dropped + ", pending " + service.Pending).ConfigureAwait(false);
            if (!await service.FlushAsync(_Timeout).ConfigureAwait(false)) throw new TimeoutException("request history did not flush");
        }

        /// <summary>
        /// Wait until management history has written, and excluded, a number of requests.
        /// </summary>
        /// <param name="service">Management history service.</param>
        /// <param name="written">Requests to a recorded path sent since the service started.</param>
        /// <param name="excluded">Requests to an excluded path sent since the service started.</param>
        /// <returns>Task.</returns>
        /// <exception cref="TimeoutException">Thrown when the requests do not arrive within 30 seconds.</exception>
        public static async Task ManagementAsync(ManagementHistoryCaptureService service, long written, long excluded = 0)
        {
            ArgumentNullException.ThrowIfNull(service);
            await UntilAsync(
                () => service.Written >= written && service.Excluded >= excluded,
                () => "management history: expected " + written + " written and " + excluded + " excluded, got " + service.Written + " and "
                    + service.Excluded + ", dropped " + service.Dropped + ", pending " + service.Pending).ConfigureAwait(false);
            if (!await service.FlushAsync(_Timeout).ConfigureAwait(false)) throw new TimeoutException("management history did not flush");
        }

        #endregion

        #region Private-Methods

        private static async Task UntilAsync(Func<bool> condition, Func<string> describe)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            while (!condition())
            {
                if (elapsed.Elapsed > _Timeout) throw new TimeoutException("timed out: " + describe());
                await Task.Delay(20).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
