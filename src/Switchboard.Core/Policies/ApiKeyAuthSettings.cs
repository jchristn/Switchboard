#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Built-in API key authentication. The key is read from <see cref="HeaderName"/> (and, when configured,
    /// from <see cref="QueryParameter"/>) and accepted when it matches an active key in <see cref="Keys"/>,
    /// or, when <see cref="UseCredentialStore"/> is true, an active, unexpired credential whose
    /// <c>ApiKeyEndpoints</c> list contains this endpoint's identifier or <c>*</c>.
    /// </summary>
    public class ApiKeyAuthSettings
    {
        #region Public-Members

        /// <summary>
        /// True to accept API keys. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Request header carrying the key. Default is <c>x-api-key</c>.
        /// </summary>
        public string HeaderName
        {
            get => _HeaderName;
            set => _HeaderName = String.IsNullOrWhiteSpace(value) ? "x-api-key" : value.Trim();
        }

        /// <summary>
        /// Optional query-string parameter carrying the key, checked when the header is absent. Query-string
        /// keys can leak into logs and browser history; prefer the header. Default is null (disabled).
        /// </summary>
        public string? QueryParameter { get; set; } = null;

        /// <summary>
        /// Keys declared in configuration. Default is empty.
        /// At most 256 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxApiKeys"/>); the management API rejects more with 400.
        /// </summary>
        public List<StaticApiKey> Keys
        {
            get => _Keys;
            set => _Keys = value ?? new List<StaticApiKey>();
        }

        /// <summary>
        /// True to also accept credentials from the credential store that are scoped to this endpoint via
        /// <c>Credential.ApiKeyEndpoints</c>. Default is true.
        /// </summary>
        public bool UseCredentialStore { get; set; } = true;

        /// <summary>
        /// True to strip the API key header (and query parameter) before forwarding the request to the origin.
        /// Default is true.
        /// </summary>
        public bool StripFromRequest { get; set; } = true;

        #endregion

        #region Private-Members

        private string _HeaderName = "x-api-key";
        private List<StaticApiKey> _Keys = new List<StaticApiKey>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ApiKeyAuthSettings()
        {
        }

        #endregion
    }
}
