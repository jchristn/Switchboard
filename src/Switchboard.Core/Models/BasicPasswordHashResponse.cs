#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Response of <c>POST /auth/basic/hash</c> (7.4.0).
    /// </summary>
    public class BasicPasswordHashResponse
    {
        #region Public-Members

        /// <summary>
        /// The hash for <c>Authentication.Basic.Users[].PasswordHash</c>:
        /// <c>pbkdf2-sha256$&lt;iterations&gt;$&lt;salt base64&gt;$&lt;hash base64&gt;</c>, with a new random salt each time.
        /// </summary>
        public string PasswordHash { get; set; } = "";

        /// <summary>
        /// Algorithm: <c>pbkdf2-sha256</c>.
        /// </summary>
        public string Algorithm { get; set; } = "pbkdf2-sha256";

        /// <summary>
        /// PBKDF2 iterations used.
        /// </summary>
        public int Iterations { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public BasicPasswordHashResponse()
        {
        }

        #endregion
    }
}
