#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Body of <c>POST /auth/basic/hash</c> (7.4.0): a password to hash for an endpoint's HTTP Basic users.
    /// </summary>
    public class BasicPasswordHashRequest
    {
        #region Public-Members

        /// <summary>
        /// Password, 8 to 256 characters. Never logged, stored, or returned (management history masks it).
        /// </summary>
        public string? Password { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public BasicPasswordHashRequest()
        {
        }

        #endregion
    }
}
