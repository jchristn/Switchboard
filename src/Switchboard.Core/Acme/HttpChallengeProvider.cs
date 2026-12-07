#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Answers HTTP-01 challenges: the ACME service fetches <c>http://{host}/.well-known/acme-challenge/{token}</c> and
    /// expects the key authorization. Pending challenges are kept in memory and, when a store is given, in the database,
    /// so another instance behind the same load balancer can answer them too.
    /// </summary>
    public sealed class HttpChallengeProvider : IAcmeChallengeProvider
    {
        #region Public-Members

        /// <summary>
        /// The path prefix the ACME service requests.
        /// </summary>
        public const string PathPrefix = "/.well-known/acme-challenge/";

        /// <inheritdoc />
        public string ChallengeType => "http-01";

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, string> _Pending = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly AcmeStore? _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store for sharing pending challenges between instances; null keeps them in memory only.</param>
        public HttpChallengeProvider(AcmeStore? store = null)
        {
            _Store = store;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task PresentAsync(string hostName, string token, string keyAuthorization, CancellationToken cancellationToken = default)
        {
            if (String.IsNullOrEmpty(token)) throw new ArgumentNullException(nameof(token));
            if (String.IsNullOrEmpty(keyAuthorization)) throw new ArgumentNullException(nameof(keyAuthorization));
            _Pending[token] = keyAuthorization;
            if (_Store != null) await _Store.WriteChallengeAsync(token, keyAuthorization, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task CleanupAsync(string hostName, string token, CancellationToken cancellationToken = default)
        {
            if (String.IsNullOrEmpty(token)) return;
            _Pending.TryRemove(token, out _);
            if (_Store != null) await _Store.DeleteChallengeAsync(token, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// The key authorization for a token, from memory or else the store.
        /// </summary>
        /// <param name="token">Challenge token.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Key authorization, or null when the token is not pending.</returns>
        public async Task<string?> FindAsync(string token, CancellationToken cancellationToken = default)
        {
            if (String.IsNullOrEmpty(token)) return null;
            if (_Pending.TryGetValue(token, out string? found)) return found;
            if (_Store == null) return null;
            return await _Store.ReadChallengeAsync(token, cancellationToken).ConfigureAwait(false);
        }

        #endregion
    }
}
