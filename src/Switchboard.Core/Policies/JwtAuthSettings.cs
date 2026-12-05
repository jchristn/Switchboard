#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Built-in JSON Web Token (JWT) bearer authentication. The token is read from the
    /// <c>Authorization: Bearer</c> header and validated for signature, lifetime, issuer, audience, and
    /// required claims. Signing keys come from a JSON Web Key Set (<see cref="JwksUrl"/>, cached and
    /// refreshed) and/or a shared HMAC secret (<see cref="SigningKey"/>).
    /// </summary>
    public class JwtAuthSettings
    {
        #region Public-Members

        /// <summary>
        /// True to accept JWT bearer tokens. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// URL of a JSON Web Key Set used to validate asymmetric signatures (RS*, PS*, ES*). Default is null.
        /// </summary>
        public string? JwksUrl { get; set; } = null;

        /// <summary>
        /// Shared secret for HMAC signatures (HS256, HS384, HS512). Interpreted as UTF-8 text unless
        /// prefixed with <c>base64:</c>. Must be at least 32 bytes. Default is null.
        /// </summary>
        public string? SigningKey { get; set; } = null;

        /// <summary>
        /// Accepted <c>iss</c> values. Empty (the default) skips issuer validation.
        /// </summary>
        public List<string> ValidIssuers
        {
            get => _ValidIssuers;
            set => _ValidIssuers = value ?? new List<string>();
        }

        /// <summary>
        /// Accepted <c>aud</c> values. Empty (the default) skips audience validation.
        /// </summary>
        public List<string> ValidAudiences
        {
            get => _ValidAudiences;
            set => _ValidAudiences = value ?? new List<string>();
        }

        /// <summary>
        /// Claims that must be present. A value of <c>*</c> requires only presence; any other value must
        /// equal one of the claim's values. Default is empty.
        /// </summary>
        public Dictionary<string, string> RequiredClaims
        {
            get => _RequiredClaims;
            set => _RequiredClaims = value ?? new Dictionary<string, string>();
        }

        /// <summary>
        /// Allowed clock skew in seconds when validating <c>exp</c> and <c>nbf</c>. Default is 60.
        /// Minimum is 0. Maximum is 3,600. Values are clamped.
        /// </summary>
        public int ClockSkewSeconds
        {
            get => _ClockSkewSeconds;
            set => _ClockSkewSeconds = Math.Clamp(value, 0, 3600);
        }

        /// <summary>
        /// Claim whose value becomes the authenticated identity (AuthContext.Identity). Default is <c>sub</c>.
        /// </summary>
        public string IdentityClaim
        {
            get => _IdentityClaim;
            set => _IdentityClaim = String.IsNullOrWhiteSpace(value) ? "sub" : value.Trim();
        }

        /// <summary>
        /// Claims to forward to the origin as request headers, keyed by claim name with the header name as
        /// the value, for example <c>{ "sub": "x-user-id" }</c>. Default is empty.
        /// </summary>
        public Dictionary<string, string> ForwardClaims
        {
            get => _ForwardClaims;
            set => _ForwardClaims = value ?? new Dictionary<string, string>();
        }

        /// <summary>
        /// Seconds between JWKS refreshes. A token whose key id is unknown also triggers a refresh, at most
        /// once every 30 seconds. Default is 3,600. Minimum is 30. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int JwksRefreshSeconds
        {
            get => _JwksRefreshSeconds;
            set => _JwksRefreshSeconds = Math.Clamp(value, 30, 86400);
        }

        /// <summary>
        /// Accepted signing algorithms, for example <c>RS256</c>. Empty (the default) accepts any algorithm
        /// the configured keys support. The <c>none</c> algorithm is never accepted.
        /// </summary>
        public List<string> AllowedAlgorithms
        {
            get => _AllowedAlgorithms;
            set => _AllowedAlgorithms = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private List<string> _ValidIssuers = new List<string>();
        private List<string> _ValidAudiences = new List<string>();
        private Dictionary<string, string> _RequiredClaims = new Dictionary<string, string>();
        private int _ClockSkewSeconds = 60;
        private string _IdentityClaim = "sub";
        private Dictionary<string, string> _ForwardClaims = new Dictionary<string, string>();
        private int _JwksRefreshSeconds = 3600;
        private List<string> _AllowedAlgorithms = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JwtAuthSettings()
        {
        }

        #endregion
    }
}
