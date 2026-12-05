#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// An API key declared directly in an endpoint's configuration. Supply either the plaintext
    /// <see cref="Key"/> or its SHA-256 hash in <see cref="KeySha256"/> (lowercase or uppercase hex);
    /// storing the hash keeps the secret out of configuration files. Matching is constant-time.
    /// </summary>
    public class StaticApiKey
    {
        #region Public-Members

        /// <summary>
        /// Display name of the key holder. Becomes the authenticated identity (AuthContext.Identity) when the
        /// key matches. Default is <c>api-key</c>.
        /// </summary>
        public string Name
        {
            get => _Name;
            set => _Name = String.IsNullOrWhiteSpace(value) ? "api-key" : value.Trim();
        }

        /// <summary>
        /// Plaintext key. Default is null.
        /// </summary>
        public string? Key { get; set; } = null;

        /// <summary>
        /// SHA-256 hash of the key as 64 hexadecimal characters. Default is null.
        /// </summary>
        public string? KeySha256 { get; set; } = null;

        /// <summary>
        /// True if the key is accepted. Default is true.
        /// </summary>
        public bool Active { get; set; } = true;

        #endregion

        #region Private-Members

        private string _Name = "api-key";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StaticApiKey()
        {
        }

        /// <summary>
        /// Instantiate with a name and plaintext key.
        /// </summary>
        /// <param name="name">Key holder name.</param>
        /// <param name="key">Plaintext key.</param>
        public StaticApiKey(string name, string key)
        {
            Name = name;
            Key = key;
        }

        #endregion
    }
}
