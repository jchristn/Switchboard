#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;

    /// <summary>
    /// Caches credential-store lookups by key hash so gateway traffic does not query (and update) the
    /// database on every request. Positive results are cached for <see cref="PositiveTtl"/>, negative results
    /// for <see cref="NegativeTtl"/>. Thread-safe.
    /// </summary>
    public class CachedCredentialLookup
    {
        #region Public-Members

        /// <summary>
        /// How long a found credential is cached. Default is 30 seconds.
        /// </summary>
        public TimeSpan PositiveTtl { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// How long a missing credential is cached. Default is 5 seconds.
        /// </summary>
        public TimeSpan NegativeTtl { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Maximum cached entries before the cache is cleared. Default is 10,000.
        /// </summary>
        public int MaxEntries { get; set; } = 10000;

        #endregion

        #region Private-Members

        private readonly Func<string, CancellationToken, Task<Credential?>> _Inner;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, Entry> _Cache = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">Uncached lookup by plaintext key.</param>
        /// <param name="clock">Clock; may be null for the system clock.</param>
        /// <exception cref="ArgumentNullException">Thrown when inner is null.</exception>
        public CachedCredentialLookup(Func<string, CancellationToken, Task<Credential?>> inner, Func<DateTime>? clock = null)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Look up a credential by plaintext key.
        /// </summary>
        /// <param name="key">Plaintext key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential, or null.</returns>
        public async Task<Credential?> LookupAsync(string key, CancellationToken token)
        {
            if (String.IsNullOrEmpty(key)) return null;
            string hash = Credential.ComputeTokenHash(key);
            DateTime now = _Clock();

            if (_Cache.TryGetValue(hash, out Entry? cached) && cached.ExpiresUtc > now)
            {
                if (cached.Credential != null && cached.Credential.ExpiresUtc.HasValue && cached.Credential.ExpiresUtc.Value <= now) return null;
                return cached.Credential;
            }

            Credential? credential = await _Inner(key, token).ConfigureAwait(false);
            if (_Cache.Count >= MaxEntries) _Cache.Clear();
            _Cache[hash] = new Entry
            {
                Credential = credential,
                ExpiresUtc = now + (credential != null ? PositiveTtl : NegativeTtl)
            };
            return credential;
        }

        /// <summary>
        /// Remove every cached entry, for example after credentials change.
        /// </summary>
        public void Clear()
        {
            _Cache.Clear();
        }

        #endregion

        #region Private-Methods

        private class Entry
        {
            public Credential? Credential = null;
            public DateTime ExpiresUtc = DateTime.MinValue;
        }

        #endregion
    }
}
