#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using Switchboard.Core.Models;

    /// <summary>
    /// The resolved caller of a management API request.
    /// </summary>
    public class ManagementPrincipal
    {
        #region Public-Members

        /// <summary>
        /// How the caller authenticated.
        /// </summary>
        public ManagementAuthMethodEnum AuthMethod { get; set; } = ManagementAuthMethodEnum.None;

        /// <summary>
        /// The user behind a credential or session; null for the admin token or when authentication is disabled.
        /// </summary>
        public UserMaster? User { get; set; } = null;

        /// <summary>
        /// The credential used; null unless <see cref="AuthMethod"/> is Credential.
        /// </summary>
        public Credential? Credential { get; set; } = null;

        /// <summary>
        /// The session used; null unless <see cref="AuthMethod"/> is Session.
        /// </summary>
        public ManagementSession? Session { get; set; } = null;

        /// <summary>
        /// True for the admin token, when authentication is disabled, or for a credential or session of a user with
        /// <see cref="UserMaster.IsAdmin"/>.
        /// </summary>
        public bool IsAdmin { get; set; } = false;

        /// <summary>
        /// True for a read-only credential.
        /// </summary>
        public bool IsReadOnly { get; set; } = false;

        /// <summary>
        /// True for a session whose user must change their password first.
        /// </summary>
        public bool MustChangePassword
        {
            get => AuthMethod == ManagementAuthMethodEnum.Session && User != null && User.MustChangePassword;
        }

        /// <summary>
        /// Short description for logs (never includes a token).
        /// </summary>
        public string Describe
        {
            get
            {
                switch (AuthMethod)
                {
                    case ManagementAuthMethodEnum.AdminToken:
                        return "the admin token";
                    case ManagementAuthMethodEnum.Credential:
                        return "user " + (User?.Username ?? "?") + " (credential " + Credential?.GUID + ")";
                    case ManagementAuthMethodEnum.Session:
                        return "user " + (User?.Username ?? "?") + " (session)";
                    default:
                        return "an unauthenticated caller (authentication disabled)";
                }
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementPrincipal()
        {
        }

        #endregion
    }
}
