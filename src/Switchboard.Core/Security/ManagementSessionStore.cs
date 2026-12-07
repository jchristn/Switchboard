#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// In-memory store of management API sign-in sessions. Tokens are opaque (<c>sbs_</c> followed by 32 random bytes,
    /// base64url) and only their SHA-256 hashes are kept. Sessions end at expiry, on logout, or when revoked for a user.
    /// Sessions do not survive a restart and are not shared across instances. Thread-safe.
    /// </summary>
    public class ManagementSessionStore
    {
        #region Public-Members

        /// <summary>
        /// Prefix of every session token.
        /// </summary>
        public static readonly string TokenPrefix = "sbs_";

        /// <summary>
        /// Clock used for creation and expiry. Defaults to <see cref="DateTime.UtcNow"/>; replaceable for tests. Never null.
        /// </summary>
        public Func<DateTime> Clock
        {
            get => _Clock;
            set => _Clock = value ?? throw new ArgumentNullException(nameof(Clock));
        }

        /// <summary>
        /// Number of sessions held, including expired sessions not yet purged.
        /// </summary>
        public int Count
        {
            get => _Sessions.Count;
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, ManagementSession> _Sessions = new ConcurrentDictionary<string, ManagementSession>(StringComparer.Ordinal);
        private Func<DateTime> _Clock = () => DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementSessionStore()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute the SHA-256 hash (base64) of a session token.
        /// </summary>
        /// <param name="token">Token.</param>
        /// <returns>Hash.</returns>
        /// <exception cref="ArgumentNullException">Thrown when token is null.</exception>
        public static string HashToken(string token)
        {
            ArgumentNullException.ThrowIfNull(token);
            return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        }

        /// <summary>
        /// Create a session for a user. Expired sessions are purged first.
        /// </summary>
        /// <param name="userGuid">User GUID.</param>
        /// <param name="lifetime">Lifetime; must be positive.</param>
        /// <param name="clientIp">Client address; may be null.</param>
        /// <param name="session">The created session.</param>
        /// <returns>The session token. Returned once; only its hash is kept.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when lifetime is not positive.</exception>
        public string Create(Guid userGuid, TimeSpan lifetime, string? clientIp, out ManagementSession session)
        {
            if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime), "Lifetime must be positive.");
            PurgeExpired();

            byte[] bytes = RandomNumberGenerator.GetBytes(32);
            string token = TokenPrefix + Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
            DateTime now = _Clock();

            session = new ManagementSession
            {
                TokenHash = HashToken(token),
                UserGUID = userGuid,
                CreatedUtc = now,
                ExpiresUtc = now.Add(lifetime),
                ClientIp = clientIp
            };

            _Sessions[session.TokenHash] = session;
            return token;
        }

        /// <summary>
        /// Look up an unexpired session by token. An expired session is removed.
        /// </summary>
        /// <param name="token">Token; may be null.</param>
        /// <returns>Session, or null when unknown or expired.</returns>
        public ManagementSession? Get(string? token)
        {
            if (String.IsNullOrEmpty(token)) return null;
            string hash = HashToken(token);
            if (!_Sessions.TryGetValue(hash, out ManagementSession? session)) return null;
            if (session.ExpiresUtc <= _Clock())
            {
                _Sessions.TryRemove(hash, out _);
                return null;
            }

            return session;
        }

        /// <summary>
        /// Whether a token was issued by this store and is still held (expired or not).
        /// </summary>
        /// <param name="token">Token; may be null.</param>
        /// <returns>True when held.</returns>
        public bool Contains(string? token)
        {
            if (String.IsNullOrEmpty(token)) return false;
            return _Sessions.ContainsKey(HashToken(token));
        }

        /// <summary>
        /// End a session.
        /// </summary>
        /// <param name="token">Token; may be null.</param>
        /// <returns>True when a session was removed.</returns>
        public bool Revoke(string? token)
        {
            if (String.IsNullOrEmpty(token)) return false;
            return _Sessions.TryRemove(HashToken(token), out _);
        }

        /// <summary>
        /// End every session of a user, optionally keeping one.
        /// </summary>
        /// <param name="userGuid">User GUID.</param>
        /// <param name="keepTokenHash">Hash of a session to keep; may be null.</param>
        /// <returns>Number of sessions removed.</returns>
        public int RevokeUser(Guid userGuid, string? keepTokenHash = null)
        {
            int removed = 0;
            List<string> hashes = _Sessions
                .Where(kvp => kvp.Value.UserGUID == userGuid && !String.Equals(kvp.Key, keepTokenHash, StringComparison.Ordinal))
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (string hash in hashes)
            {
                if (_Sessions.TryRemove(hash, out _)) removed++;
            }

            return removed;
        }

        /// <summary>
        /// Number of unexpired sessions for a user.
        /// </summary>
        /// <param name="userGuid">User GUID.</param>
        /// <returns>Count.</returns>
        public int CountForUser(Guid userGuid)
        {
            DateTime now = _Clock();
            return _Sessions.Values.Count(s => s.UserGUID == userGuid && s.ExpiresUtc > now);
        }

        /// <summary>
        /// Remove expired sessions.
        /// </summary>
        /// <returns>Number removed.</returns>
        public int PurgeExpired()
        {
            DateTime now = _Clock();
            int removed = 0;
            foreach (KeyValuePair<string, ManagementSession> kvp in _Sessions)
            {
                if (kvp.Value.ExpiresUtc <= now && _Sessions.TryRemove(kvp.Key, out _)) removed++;
            }

            return removed;
        }

        #endregion
    }
}
