#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Response of <c>POST /users/{guid}/password/reset</c>.
    /// </summary>
    public class PasswordResetResponse
    {
        #region Public-Members

        /// <summary>
        /// User GUID.
        /// </summary>
        public Guid UserGUID { get; set; } = Guid.Empty;

        /// <summary>
        /// Random 16-character temporary password. Shown once.
        /// </summary>
        public string TemporaryPassword { get; set; } = String.Empty;

        /// <summary>
        /// Always true: the user must change the temporary password at sign-in.
        /// </summary>
        public bool MustChangePassword { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PasswordResetResponse()
        {
        }

        #endregion
    }
}
