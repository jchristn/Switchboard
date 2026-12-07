#nullable enable

using Switchboard;

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Settings for the Management API.
    /// </summary>
    public class ManagementSettings
    {
        #region Public-Members

        /// <summary>
        /// Enable or disable the Management API.
        /// Default is true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Base path for the Management API.
        /// Default is /_sb/v1.0/.
        /// </summary>
        public string BasePath
        {
            get => _BasePath;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) value = "/_sb/v1.0/";
                if (!value.EndsWith("/")) value += "/";
                if (!value.StartsWith("/")) value = "/" + value;
                _BasePath = value;
            }
        }

        /// <summary>
        /// Admin bearer token for authentication.
        /// Default is "sbadmin".
        /// </summary>
        public string? AdminToken { get; set; } = "sbadmin";

        /// <summary>
        /// True to require authentication for all management endpoints.
        /// Default is true.
        /// </summary>
        public bool RequireAuthentication { get; set; } = true;

        /// <summary>
        /// Key used to encrypt credential bearer tokens at rest (AES-256-GCM) so an administrator can reveal them later
        /// through <c>POST /credentials/{guid}/reveal</c>. Base64 encoding of at least 32 random bytes.
        /// Default is null: on startup Switchboard generates a key and writes it to the settings file so it survives
        /// restarts. Changing or removing the key makes previously stored tokens unrecoverable (reveal returns 409 until
        /// the credential is regenerated); existing tokens keep working for authentication. Restart required.
        /// Masked by the management settings API.
        /// </summary>
        public string? SecretEncryptionKey { get; set; } = null;

        /// <summary>
        /// Lifetime in minutes of a sign-in session created by <c>POST /login</c>. Sessions expire this long after
        /// sign-in; there is no sliding renewal. Default is 480 (8 hours). Minimum 5, maximum 10080 (7 days); values
        /// outside the range are clamped. Applies to sessions created after a change.
        /// </summary>
        public int SessionLifetimeMinutes
        {
            get => _SessionLifetimeMinutes;
            set
            {
                if (value < 5) value = 5;
                if (value > 10080) value = 10080;
                _SessionLifetimeMinutes = value;
            }
        }

        #endregion

        #region Private-Members

        private string _BasePath = "/_sb/v1.0/";
        private int _SessionLifetimeMinutes = 480;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementSettings()
        {
        }

        #endregion
    }
}
