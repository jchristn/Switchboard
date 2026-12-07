#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Body of <c>PUT /me/password</c>.
    /// </summary>
    public class ChangePasswordRequest
    {
        #region Public-Members

        /// <summary>
        /// Current password. Never logged.
        /// </summary>
        public string? CurrentPassword { get; set; } = null;

        /// <summary>
        /// New password, 8 to 256 characters. Never logged.
        /// </summary>
        public string? NewPassword { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ChangePasswordRequest()
        {
        }

        #endregion
    }
}
