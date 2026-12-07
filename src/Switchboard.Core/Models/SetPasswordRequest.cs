#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Body of <c>PUT /users/{guid}/password</c>.
    /// </summary>
    public class SetPasswordRequest
    {
        #region Public-Members

        /// <summary>
        /// New password, 8 to 256 characters. Never logged or returned.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// True to require the user to change the password at next sign-in. Default false.
        /// </summary>
        public bool MustChangePassword { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SetPasswordRequest()
        {
        }

        #endregion
    }
}
