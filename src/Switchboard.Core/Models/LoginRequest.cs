#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Body of <c>POST /login</c>.
    /// </summary>
    public class LoginRequest
    {
        #region Public-Members

        /// <summary>
        /// Username or email address.
        /// </summary>
        public string? Username { get; set; } = null;

        /// <summary>
        /// Password. Never logged.
        /// </summary>
        public string? Password { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LoginRequest()
        {
        }

        #endregion
    }
}
