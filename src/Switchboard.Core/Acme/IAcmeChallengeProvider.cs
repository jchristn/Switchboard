#nullable enable

namespace Switchboard.Core.Acme
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Proves control of a host name to the ACME service by publishing a challenge response. HTTP-01
    /// (<see cref="HttpChallengeProvider"/>) is built in; a DNS-01 provider (needed for wildcard names) would
    /// implement this interface too.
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
    }
}
