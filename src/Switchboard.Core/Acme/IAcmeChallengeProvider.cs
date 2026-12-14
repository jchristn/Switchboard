#nullable enable

namespace Switchboard.Core.Acme
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Proves control of a host name to the ACME service by publishing a challenge response. HTTP-01
    /// (<see cref="HttpChallengeProvider"/>) and DNS-01 (<see cref="DnsChallengeProvider"/>, needed for wildcard names)
    /// are built in. For one order, <see cref="AcmeClient"/> presents every pending challenge, calls
    /// <see cref="WaitUntilReadyAsync"/> once, asks the service to validate them, and cleans each up afterwards.
    /// </summary>
    public interface IAcmeChallengeProvider
    {
        /// <summary>
        /// The ACME challenge type this provider answers, for example <c>http-01</c>.
        /// </summary>
        string ChallengeType { get; }

        /// <summary>
        /// Publish the response for a challenge, before the ACME service is asked to validate it.
        /// </summary>
        /// <param name="hostName">Host name being validated.</param>
        /// <param name="token">Challenge token.</param>
        /// <param name="keyAuthorization">Key authorization (<c>{token}.{account key thumbprint}</c>).</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task PresentAsync(string hostName, string token, string keyAuthorization, CancellationToken cancellationToken = default);

        /// <summary>
        /// Remove a published response once the challenge is finished (validated or not).
        /// </summary>
        /// <param name="hostName">Host name.</param>
        /// <param name="token">Challenge token.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CleanupAsync(string hostName, string token, CancellationToken cancellationToken = default);

        /// <summary>
        /// Wait until every response presented so far can be seen by the ACME service (7.4.0), before it is asked to
        /// validate them. The default returns at once; DNS-01 waits for the records to propagate.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WaitUntilReadyAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
