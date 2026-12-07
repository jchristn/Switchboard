#nullable enable

namespace Switchboard.Core.Security
{
    using System;

    /// <summary>
    /// A management API sign-in session created by <c>POST /login</c>. The token itself is never stored; sessions are
    /// keyed by the SHA-256 hash of the token.
    /// </summary>
    public class ManagementSession
    {
        #region Public-Members

        /// <summary>
        /// SHA-256 hash of the session token (base64). Never null.
        /// </summary>
        public string TokenHash
        {
            get => _TokenHash;
            set => _TokenHash = value ?? throw new ArgumentNullException(nameof(TokenHash));
        }

        /// <summary>
        /// GUID of the signed-in user.
        /// </summary>
        public Guid UserGUID { get; set; } = Guid.Empty;

        /// <summary>
        /// Timestamp (UTC) when the session was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Timestamp (UTC) when the session expires.
        /// </summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Client address that signed in; may be null.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        #endregion

        #region Private-Members

        private string _TokenHash = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementSession()
        {
        }

        #endregion
    }
}
