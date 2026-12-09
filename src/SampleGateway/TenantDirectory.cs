namespace SampleGateway
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;

    /// <summary>
    /// The sample's static token table. A real gateway would look tenants up in its own store; the hooks would not
    /// change. Thread safe (read only).
    /// </summary>
    public static class TenantDirectory
    {
        #region Public-Members

        /// <summary>
        /// Every tenant, in a fixed order. Never null.
        /// </summary>
        public static IReadOnlyList<Tenant> All => _Tenants;

        #endregion

        #region Private-Members

        private static readonly List<Tenant> _Tenants = new List<Tenant>
        {
            new Tenant("acme", "acme-token", false, new Dictionary<string, string>
            {
                { "images", "p-7f3a91" },
                { "videos", "p-c04d22" }
            }),
            new Tenant("initech", "initech-token", false, new Dictionary<string, string>
            {
                { "images", "p-1b9e55" }
            }),
            new Tenant("globex", "globex-token", true, new Dictionary<string, string>
            {
                { "images", "p-90aa13" }
            })
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find the tenant that owns a bearer token.
        /// </summary>
        /// <param name="token">Token; null or empty finds nothing.</param>
        /// <returns>The tenant, or null.</returns>
        public static Tenant? FindByToken(string? token)
        {
            if (String.IsNullOrEmpty(token)) return null;
            return _Tenants.FirstOrDefault(t => String.Equals(t.Token, token, StringComparison.Ordinal));
        }

        /// <summary>
        /// Find a tenant by identifier.
        /// </summary>
        /// <param name="id">Tenant identifier; null finds nothing.</param>
        /// <returns>The tenant, or null.</returns>
        public static Tenant? FindById(string? id)
        {
            if (String.IsNullOrEmpty(id)) return null;
            return _Tenants.FirstOrDefault(t => String.Equals(t.Id, id, StringComparison.Ordinal));
        }

        /// <summary>
        /// The bearer token of an <c>Authorization: Bearer ...</c> header.
        /// </summary>
        /// <param name="headers">Request headers; null finds nothing.</param>
        /// <returns>The token, or null when the header is missing or not a bearer token.</returns>
        public static string? BearerToken(NameValueCollection? headers)
        {
            string? value = headers?.Get("Authorization");
            if (value == null || !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
            string token = value.Substring("Bearer ".Length).Trim();
            return token.Length == 0 ? null : token;
        }

        #endregion
    }
}
