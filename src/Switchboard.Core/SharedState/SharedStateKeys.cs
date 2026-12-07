#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Key layout in the shared state store. Client-supplied parts (rate limit partition keys, learned affinity values)
    /// are stored only as a SHA-256 digest, so the store, its logs, and its key listings never hold them in clear text,
    /// and every key has a bounded length. Remote stores add their <c>KeyPrefix</c> in front. Thread-safe.
    /// </summary>
    public static class SharedStateKeys
    {
        #region Public-Methods

        /// <summary>
        /// Key of a shared rate limit counter: <c>rl|{endpoint}|{window seconds}|{digest of key}|{window index}</c>.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier. Null is treated as empty.</param>
        /// <param name="windowSeconds">Window length in seconds.</param>
        /// <param name="partitionKey">Partition key (client IP, header value, and so on). Null is treated as empty.</param>
        /// <param name="windowIndex">Window number since the Unix epoch.</param>
        /// <returns>The key; never null.</returns>
        public static string RateLimit(string? endpoint, int windowSeconds, string? partitionKey, long windowIndex)
        {
            return "rl|" + (endpoint ?? "") + "|" + windowSeconds.ToString(CultureInfo.InvariantCulture)
                + "|" + Digest(partitionKey) + "|" + windowIndex.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Key of a learned affinity entry: <c>aff|{endpoint}|{digest of value}</c>.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier. Null is treated as empty.</param>
        /// <param name="value">Learned value (for example an MCP session ID). Null is treated as empty.</param>
        /// <returns>The key; never null.</returns>
        public static string Affinity(string? endpoint, string? value)
        {
            return "aff|" + (endpoint ?? "") + "|" + Digest(value);
        }

        /// <summary>
        /// Lowercase hexadecimal SHA-256 digest of a value's UTF-8 bytes, truncated to 32 characters (128 bits).
        /// </summary>
        /// <param name="value">Value. Null is treated as empty.</param>
        /// <returns>32 hexadecimal characters; never null.</returns>
        public static string Digest(string? value)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value ?? ""));
            return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
        }

        #endregion
    }
}
