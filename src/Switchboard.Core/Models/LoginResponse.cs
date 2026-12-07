#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Response of a successful <c>POST /login</c>.
    /// </summary>
    public class LoginResponse
    {
        #region Public-Members

        /// <summary>
        /// Opaque session token; send it as <c>Authorization: Bearer &lt;token&gt;</c>.
        /// </summary>
        public string Token { get; set; } = String.Empty;

        /// <summary>
        /// Timestamp (UTC) when the session expires.
        /// </summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// True when the user must change their password before using anything other than <c>GET /me</c>,
        /// <c>PUT /me/password</c>, and <c>POST /logout</c>.
        /// </summary>
        public bool MustChangePassword { get; set; } = false;

        /// <summary>
        /// True when the user signed in with the default administrator password. Clients should suggest a change,
        /// which the user may skip; unlike <see cref="MustChangePassword"/>, nothing is blocked.
        /// </summary>
        public bool UsingDefaultPassword { get; set; } = false;

        /// <summary>
        /// The signed-in user; may be null.
        /// </summary>
        public UserMaster? User { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LoginResponse()
        {
        }

        #endregion
    }
}
