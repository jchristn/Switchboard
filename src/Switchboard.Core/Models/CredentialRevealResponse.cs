#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Response of <c>POST /credentials/{guid}/reveal</c>.
    /// </summary>
    public class CredentialRevealResponse
    {
        #region Public-Members

        /// <summary>
        /// Credential GUID.
        /// </summary>
        public Guid CredentialGUID { get; set; } = Guid.Empty;

        /// <summary>
        /// The credential's bearer token in plain text.
        /// </summary>
        public string BearerToken { get; set; } = String.Empty;

        /// <summary>
        /// Timestamp (UTC) of the reveal.
        /// </summary>
        public DateTime RevealedUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CredentialRevealResponse()
        {
        }

        #endregion
    }
}
