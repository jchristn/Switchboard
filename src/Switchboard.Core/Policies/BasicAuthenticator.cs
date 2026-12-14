#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using Switchboard.Core.Security;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Validates HTTP Basic credentials (RFC 7617) against the users of <see cref="BasicAuthSettings"/>. Passwords are
    /// verified with <see cref="PasswordHasher"/> (PBKDF2-HMAC-SHA256, constant-time comparison of the derived bytes); an
    /// unknown user costs one verification against a dummy hash, so timing does not reveal which users exist. Results
    /// (success and failure) are cached by an HMAC, keyed with a random per-instance key, of the user name, the presented
    /// password, and the stored hash, so the slow hash runs once per distinct credential and a changed hash or password
    /// never matches an old entry; no password is kept in memory. The cache holds at most
    /// <see cref="CacheMaxEntries"/> entries and is emptied when full. Thread-safe.
    /// </summary>
    public class BasicAuthenticator
    {
        #region Public-Members

        /// <summary>
        /// Most cached verification results; the cache is emptied when it is full. Default is 10,000. Minimum is 1.
        /// Maximum is 1,000,000. Values are clamped.
        /// </summary>
        public int CacheMaxEntries
        {
            get => _CacheMaxEntries;
            set => _CacheMaxEntries = Math.Clamp(value, 1, 1000000);
        }

        /// <summary>
        /// Number of cached verification results.
        /// </summary>
        public int CacheCount
        {
            get => _Cache.Count;
        }

        /// <summary>
        /// Number of password hash computations performed (cache misses), for tests and diagnostics.
        /// </summary>
        public long HashComputations
        {
            get => Interlocked.Read(ref _HashComputations);
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, bool> _Cache = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        private readonly byte[] _CacheKey = RandomNumberGenerator.GetBytes(32);
        private int _CacheMaxEntries = 10000;
        private long _HashComputations = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public BasicAuthenticator()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Hash a password for <see cref="BasicAuthUser.PasswordHash"/> with <see cref="PasswordHasher.DefaultIterations"/>
        /// iterations and a new random salt. The same code serves <c>POST /_sb/v1.0/auth/basic/hash</c>.
        /// </summary>
        /// <param name="password">Password; 1 to 256 characters.</param>
        /// <returns>The encoded hash.</returns>
        /// <exception cref="ArgumentNullException">Thrown when password is null.</exception>
        /// <exception cref="ArgumentException">Thrown when password is empty or longer than 256 characters.</exception>
        public static string HashPassword(string password)
        {
            ArgumentNullException.ThrowIfNull(password);
            if (password.Length == 0) throw new ArgumentException("A password is required.", nameof(password));
            if (password.Length > PasswordHasher.MaximumLength) throw new ArgumentException("The password must be at most " + PasswordHasher.MaximumLength + " characters.", nameof(password));
            return PasswordHasher.Hash(password);
        }

        /// <summary>
        /// Build the <c>WWW-Authenticate</c> challenge for a realm: <c>Basic realm="...", charset="UTF-8"</c>.
        /// </summary>
        /// <param name="realm">Realm; null or whitespace uses <c>Switchboard</c>. Quotes and backslashes are removed.</param>
        /// <returns>Challenge.</returns>
        public static string Challenge(string? realm)
        {
            string r = String.IsNullOrWhiteSpace(realm) ? "Switchboard" : realm.Trim();
            StringBuilder sb = new StringBuilder(r.Length);
            foreach (char c in r)
            {
                if (c == '"' || c == '\\' || Char.IsControl(c)) continue;
                sb.Append(c);
            }
            return "Basic realm=\"" + sb.ToString() + "\", charset=\"UTF-8\"";
        }

        /// <summary>
        /// Read Basic credentials from a request's <c>Authorization</c> header: the scheme (any case), then Base64 of
        /// UTF-8 <c>user:password</c>, split at the first colon.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="username">User name, or null.</param>
        /// <param name="password">Password, or null.</param>
        /// <returns>True when the header carries well-formed Basic credentials.</returns>
        public static bool TryReadCredentials(RequestFacts? facts, out string? username, out string? password)
        {
            username = null;
            password = null;
            string? header = facts?.Headers.Get("Authorization");
            return TryParseHeader(header, out username, out password);
        }

        /// <summary>
        /// Parse an <c>Authorization</c> header value carrying Basic credentials.
        /// </summary>
        /// <param name="header">Header value; may be null.</param>
        /// <param name="username">User name, or null.</param>
        /// <param name="password">Password, or null.</param>
        /// <returns>True when well formed.</returns>
        public static bool TryParseHeader(string? header, out string? username, out string? password)
        {
            username = null;
            password = null;
            if (String.IsNullOrWhiteSpace(header)) return false;
            string h = header.Trim();
            if (h.Length < 6 || !h.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
            string encoded = h.Substring(6).Trim();
            if (encoded.Length == 0 || encoded.Length > 4096) return false;

            string decoded;
            try
            {
                decoded = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded));
            }
            catch (FormatException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }

            int colon = decoded.IndexOf(':');
            if (colon < 0) return false;
            username = decoded.Substring(0, colon);
            password = decoded.Substring(colon + 1);
            return true;
        }

        /// <summary>
        /// Authenticate a request with HTTP Basic credentials. The password check is CPU work (a cache miss runs PBKDF2),
        /// so this method is synchronous.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="settings">Basic settings.</param>
        /// <returns>Outcome; never null. A failure carries the challenge for <c>WWW-Authenticate</c>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public AuthenticationOutcome Authenticate(RequestFacts? facts, BasicAuthSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            string challenge = Challenge(settings.Realm);

            if (!TryReadCredentials(facts, out string? username, out string? password) || username == null || password == null)
                return AuthenticationOutcome.Fail("Basic credentials are missing.", challenge, TelemetryLabels.AuthReason.Missing);

            return Verify(username, password, settings, challenge);
        }

        /// <summary>
        /// Check a user name and password against the settings.
        /// </summary>
        /// <param name="username">User name.</param>
        /// <param name="password">Password.</param>
        /// <param name="settings">Basic settings.</param>
        /// <returns>Outcome; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public AuthenticationOutcome Verify(string username, string password, BasicAuthSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return Verify(username, password, settings, Challenge(settings.Realm));
        }

        /// <summary>
        /// Empty the verification cache.
        /// </summary>
        public void ClearCache()
        {
            _Cache.Clear();
        }

        #endregion

        #region Private-Methods

        private AuthenticationOutcome Verify(string username, string password, BasicAuthSettings settings, string challenge)
        {
            ArgumentNullException.ThrowIfNull(username);
            ArgumentNullException.ThrowIfNull(password);

            BasicAuthUser? user = null;
            foreach (BasicAuthUser candidate in settings.Users)
            {
                if (candidate != null && String.Equals(candidate.Username, username, StringComparison.Ordinal))
                {
                    user = candidate;
                    break;
                }
            }

            bool matched = CheckPassword(username, password, user?.PasswordHash);
            if (user == null || !matched)
                return AuthenticationOutcome.Fail("Basic credentials are not valid.", challenge, TelemetryLabels.AuthReason.Invalid);
            if (!user.Active)
                return AuthenticationOutcome.Fail("Basic user is inactive.", challenge, TelemetryLabels.AuthReason.Inactive);

            return AuthenticationOutcome.Succeed(user.Username, "Basic");
        }

        private bool CheckPassword(string username, string password, string? storedHash)
        {
            string key = CacheKey(username, password, storedHash ?? "");
            if (_Cache.TryGetValue(key, out bool cached)) return cached;

            Interlocked.Increment(ref _HashComputations);
            bool result = storedHash == null
                ? PasswordHasher.VerifyDummy(password)
                : PasswordHasher.Verify(password, storedHash);

            if (_Cache.Count >= _CacheMaxEntries) _Cache.Clear();
            _Cache[key] = result;
            return result;
        }

        private string CacheKey(string username, string password, string storedHash)
        {
            byte[] user = Encoding.UTF8.GetBytes(username);
            byte[] pass = Encoding.UTF8.GetBytes(password);
            byte[] hash = Encoding.UTF8.GetBytes(storedHash);
            byte[] buffer = new byte[12 + user.Length + pass.Length + hash.Length];
            int offset = 0;
            offset = Append(buffer, offset, user);
            offset = Append(buffer, offset, pass);
            Append(buffer, offset, hash);
            byte[] mac = HMACSHA256.HashData(_CacheKey, buffer);
            CryptographicOperations.ZeroMemory(pass);
            CryptographicOperations.ZeroMemory(buffer);
            return Convert.ToBase64String(mac);
        }

        private static int Append(byte[] buffer, int offset, byte[] value)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), value.Length);
            offset += 4;
            Buffer.BlockCopy(value, 0, buffer, offset, value.Length);
            return offset + value.Length;
        }

        #endregion
    }
}
