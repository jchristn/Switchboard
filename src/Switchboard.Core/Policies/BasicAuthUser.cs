#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// A user accepted by HTTP Basic authentication (<see cref="BasicAuthSettings"/>). Only a password hash is stored:
    /// a PBKDF2-HMAC-SHA256 string in the <c>pbkdf2-sha256$&lt;iterations&gt;$&lt;salt base64&gt;$&lt;hash base64&gt;</c>
    /// format, made with <c>POST /_sb/v1.0/auth/basic/hash</c>, the dashboard, or
    /// <see cref="BasicAuthenticator.HashPassword(string)"/>. There is no plaintext password field.
    /// </summary>
    public class BasicAuthUser
    {
        #region Public-Members

        /// <summary>
        /// User name, compared exactly (case-sensitive). Becomes the authenticated identity
        /// (<c>AuthContext.Identity</c>). Must not contain a colon or control characters. Default is empty; leading
        /// and trailing whitespace is removed.
        /// </summary>
        public string Username
        {
            get => _Username;
            set => _Username = value?.Trim() ?? "";
        }

        /// <summary>
        /// The password hash (see the class remarks). The hash is not a secret in the way a password is, but treat it
        /// as sensitive: it allows offline guessing. Default is empty; leading and trailing whitespace is removed.
        /// </summary>
        public string PasswordHash
        {
            get => _PasswordHash;
            set => _PasswordHash = value?.Trim() ?? "";
        }

        /// <summary>
        /// True if the user is accepted. Default is true.
        /// </summary>
        public bool Active { get; set; } = true;

        #endregion

        #region Private-Members

        private string _Username = "";
        private string _PasswordHash = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public BasicAuthUser()
        {
        }

        /// <summary>
        /// Instantiate with a user name and password hash.
        /// </summary>
        /// <param name="username">User name.</param>
        /// <param name="passwordHash">Password hash.</param>
        public BasicAuthUser(string username, string passwordHash)
        {
            Username = username;
            PasswordHash = passwordHash;
        }

        #endregion
    }
}
